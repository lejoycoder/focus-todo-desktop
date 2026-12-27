using Avalonia.Controls;
using Avalonia.Platform.Storage;
using FocusTodo.Core;

namespace FocusTodo.Desktop.Views;

public partial class MainView
{
    private void ListEditor(TodoList? list)
    {
        var name = new TextBox { Name = "ListName", Text = list?.Title, Watermark = "分类名称", MaxLength = 40 };
        ShowDialog(list == null ? "新建分类" : "重命名分类", name, "保存", () =>
        {
            if (string.IsNullOrWhiteSpace(name.Text)) throw new ArgumentException("请输入分类名称");
            return list == null ? vm.CreateListAsync(name.Text) : vm.RenameAsync(list.Id, name.Text);
        }, name);
    }

    private IEnumerable<MenuItem> ListOptions()
    {
        yield return Option("应用设置", ShowSettings);
        var list = vm.Store.Lists.Single(l => l.Id == vm.CurrentList);
        yield return Option("重命名 · " + list.Title, () => ListEditor(list));
        if (list.Id != "default")
            yield return Option("删除分类", () => Confirm("删除分类", $"删除「{list.Title}」并将待办移回默认分类？",
                () => vm.DeleteListAsync(list.Id)));
        yield return Option(vm.ArchivedOnly ? "退出归档" : "查看归档", () =>
        {
            vm.Query = vm.Query with { Completed = DoneRange.Any };
            vm.ArchivedOnly = !vm.ArchivedOnly;
        });
        yield return Option("导入 JSON 或 Markdown", () => _ = Run(() => TransferAsync(null)));
        yield return Option("备份全部 · JSON", () => _ = Run(() => TransferAsync("json")));
        yield return Option("导出 " + list.Title + " · Markdown", () => _ = Run(() => TransferAsync("md")));
    }

    private bool pickingFile;

    private async Task TransferAsync(string? extension)
    {
        pickingFile = true;
        Interaction(false);
        try
        {
            var storage = TopLevel.GetTopLevel(this)!.StorageProvider;
            if (extension == null)
            {
                var selected = await storage.OpenFilePickerAsync(new()
                {
                    Title = "导入待办", AllowMultiple = false,
                    FileTypeFilter = [new("待办文件") { Patterns = ["*.json", "*.md", "*.markdown"] }]
                });
                if (selected.Count == 0) return;
                await using var stream = await selected[0].OpenReadAsync();
                using var reader = new StreamReader(stream);
                await vm.ImportAsync(await reader.ReadToEndAsync());
                Notify("导入完成");
            }
            else
            {
                var destination = await storage.SaveFilePickerAsync(new()
                {
                    Title = "导出待办", SuggestedFileName = "focus-todo." + extension, DefaultExtension = extension
                });
                if (destination == null) return;
                var content = extension == "json" ? vm.ExportJson() : vm.ExportMarkdown();
                await using var output = await destination.OpenWriteAsync();
                output.SetLength(0);
                await using var writer = new StreamWriter(output);
                await writer.WriteAsync(content);
                Notify("导出完成");
            }
        }
        finally { pickingFile = false; Interaction(false); }
    }
}
