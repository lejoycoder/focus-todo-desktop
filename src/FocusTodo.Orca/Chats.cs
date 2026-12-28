using System.Diagnostics;
using System.Text.RegularExpressions;
using FocusTodo.Core;

namespace FocusTodo.Orca;

public record Chat(BotRef Bot, string Id, string? Title, long? Activity, string? Asked, bool Home);

public sealed partial class OrcaCatalog
{
    private readonly Cache<Chat[]> chats = new(clock, 10);
    public Task<Chat[]> ChatsAsync() => chats.Get(async () =>
        (await LocalAsync(bot => RunThrottledAsync(() => ReadChatsAsync(bot)))).OrderByDescending(c => c.Activity).ToArray());

    internal Task<Chat[]> ReadChatsAsync(BotRef bot) => cli.CallAsync(result =>
        result.Rows("chats").Where(c => c.Prop("id").Word() != null && !c.Prop("closed").Flag())
            .Select(c => new Chat(bot, c.Prop("id").Word()!, c.Prop("title").Word(), c.Prop("lastActivityAt").Number(),
                c.Prop("lastAsked").Word(), c.Prop("home").Flag())).ToArray(),
        "bot", "chats", "--bot", bot.Name);
}

public sealed partial class OrcaBridge
{
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, bool> sending = new();

    static Todo WithChat(Todo t, BotRef bot, BotChatLink chat) => t with
    {
        Bot = bot, BotChat = chat, BotItem = SameChat(chat, t.BotItem) ? t.BotItem : null
    };

    public Task BindChatAsync(string id, Chat? chat) => EditAsync(id, t => chat == null
        ? t with { BotChat = null }
        : WithChat(t, chat.Bot, new(chat.Bot.Name, Now) { ChatId = chat.Id, BotId = chat.Bot.Id, Title = chat.Title }));

    public static bool CanResume(Todo t, BotRef bot) =>
        t.BotChat is { Server: null, ChatId: not null } chat && SameBot(chat, bot);

    private async Task<Chat[]?> ProbeAsync(BotRef bot)
    {
        try { return await Catalog.ReadChatsAsync(bot); }
        catch (OrcaException e) { Trace.WriteLine(e); return null; }
    }

    private async Task<string?> DiscoverAsync(BotRef bot, Chat[]? before, long start, SendPayload payload)
    {
        static string Normalize(string text) => Regex.Replace(text, @"\s+", " ").Trim().ToLowerInvariant();
        var needle = Normalize(payload.Generic ? payload.Body : payload.Subject);
        foreach (int delay in new[] { 0, 250, 500 })
        {
            await Task.Delay(TimeSpan.FromMilliseconds(delay), clock, cli.Stopping);
            var candidates = (await ProbeAsync(bot) ?? []).Where(c => !c.Home && (before == null
                ? c.Activity >= start - (payload.Generic ? 0 : 1000)
                : !before.Any(b => b.Id == c.Id))).ToArray();
            int Score(Chat c)
            {
                var asked = Normalize(c.Asked ?? "");
                if (payload.Generic) return asked.Contains(needle) ? 1 : 0;
                var title = Normalize(c.Title ?? "");
                if (Regex.Replace(title, @"^(?:focus-todo|todo|subject):\s*", "") == needle) return 2;
                if (title.Contains(needle) || asked.Contains(needle)) return 1;
                return before != null && candidates.Length == 1 ? 1 : 0;
            }
            var top = candidates.GroupBy(Score).OrderByDescending(g => g.Key).FirstOrDefault();
            if (top is { Key: > 0 } && top.Count() == 1) return top.First().Id;
        }
        return null;
    }

    public async Task<string> SendAsync(Todo todo, BotRef bot, string note, bool resume, bool open)
    {
        if (!sending.TryAdd(todo.Id, true)) throw new OrcaException("该待办正在发送中");
        try
        {
            if (resume && !CanResume(todo, bot)) throw new OrcaException("无法续发，请另开新聊天");
            var target = resume ? todo.BotChat!.ChatId : null;
            var payload = SendPayload.Build(todo.Text, note, resume);
            var before = !resume && bot.Server == null ? await ProbeAsync(bot) : null;
            var started = Now;
            var result = await SubmitAsync(bot, target, payload);
            var id = target ?? result.ChatId;
            if (id == null && bot.Server == null) id = await DiscoverAsync(bot, before, started, payload);
            if (!resume && id != null)
            {
                List<string> args = ["chat", "rename"];
                if (bot.Server != null) args.AddRange(["--environment", bot.Server]);
                args.AddRange(["--session", Regex.Replace(id, "^chat:", ""), "--name", payload.Title]);
                try { await cli.CallAsync(_ => 0, args.ToArray()); }
                catch (OrcaException ex) { Trace.WriteLine(ex); }
            }
            var messageId = result.MessageId;
            var chat = new BotChatLink(bot.Name, Now)
            {
                BotId = bot.Id, Server = bot.Server, ChatId = id, Title = payload.Title, MessageId = messageId
            };
            bool linked = false;
            try
            {
                await EditAsync(todo.Id, live =>
                {
                    if (resume && (!CanResume(live, bot) || live.BotChat!.ChatId != target)) return live;
                    linked = true;
                    return resume ? live with { BotChat = live.BotChat! with { SentAt = Now, MessageId = messageId } }
                        : WithChat(live, bot, chat);
                });
            }
            catch (Exception e) { return "已发送，回链保存失败 " + e.Message; }
            if (!linked) return "已发送，待办或对话已变化，未覆盖回链";
            if (!open) return "已发送";
            try { return "已发送，" + await OpenChatAsync(chat); }
            catch (Exception e) { return "已发送，打开失败 " + e.Message; }
        }
        finally { sending.TryRemove(todo.Id, out _); }
    }

    private readonly record struct SubmitResult(string? ChatId, string? MessageId);

    private async Task<SubmitResult> SubmitAsync(BotRef bot, string? target, SendPayload payload)
    {
        List<string> args = ["orchestration", "send", "--from", "todo"];
        if (bot.Server != null) args.AddRange(["--on", bot.Server]);
        args.AddRange(["--to", "bot:" + bot.Name, "--chat", target ?? "new", "--type", "handoff", "--subject", payload.Subject]);
        string? file = null;
        try
        {
            if (payload.Body.Length > 0)
            {
                file = Path.GetTempFileName();
                await File.WriteAllTextAsync(file, payload.Body, cli.Stopping);
                args.AddRange(["--body-file", file]);
            }
            return await cli.CallAsync(el => new SubmitResult(
                el.Prop("chatId").Word() ?? el.Prop("chat").Prop("id").Word() ?? el.Prop("newChatId").Word() ?? el.Prop("targetChatId").Word(),
                el.Prop("messageId").Word() ?? el.Prop("message").Prop("id").Word() ?? el.Prop("id").Word()),
                [.. args, "--full"]);
        }
        finally
        {
            if (file != null) File.Delete(file);
        }
    }
}

public record SendPayload(string Subject, string Body, string Title, bool Generic)
{
    public static SendPayload Build(string source, string note, bool resume)
    {
        static string TrimLines(string s) => Regex.Replace(s, @"\A(?:[^\S\r\n]*(?:\r\n?|\n))+|(?:(?:\r\n?|\n)[^\S\r\n]*)+\z", "");
        var text = TrimLines(source);
        var lines = new Regex(@"\r\n?|\n").Split(text, 2);
        var first = Regex.Replace(lines[0].Trim(), @"^#{1,6}(?:\s+|$)", "").Trim();
        bool generic = first.Length is 0 or > 60 || Regex.IsMatch(first, @"^(?:-|[*+](?:\s|$)|\d+[.)](?:\s|$)|>|~~~|\x60{3})");
        var body = generic ? text : TrimLines(lines.ElementAtOrDefault(1) ?? "");
        if (note.Trim().Length > 0) body += (body.Length > 0 ? "\n\n" : "") + "补充说明：" + note.Trim();
        return new(generic ? resume ? "续发待办" : "待办任务" : first, body, first.Length == 0 ? "Focus Todo" : first, generic);
    }
}
