using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using FocusTodo.Core;
using Lucide.Avalonia;

namespace FocusTodo.Desktop.Views;

public partial class MainView
{
    private void ListEditor(TodoList? list)
    {
        var name = new TextBox
        {
            Name = "ListName",
            Text = list?.Title,
            Watermark = "输入分类名称",
            MaxLength = 40
        };
        ShowDialog(
            list == null ? "新建分类" : "重命名分类",
            LucideIconKind.FolderPlus,
            LabeledField("分类名称", name),
            "保存",
            () =>
            {
                if (string.IsNullOrWhiteSpace(name.Text)) throw new ArgumentException("请输入分类名称");
                return list == null ? vm.CreateListAsync(name.Text) : vm.RenameAsync(list.Id, name.Text);
            },
            focus: name);
    }

    private void ShowManageCategories()
    {
        var listRows = new StackPanel { Spacing = 6 };
        foreach (var list in vm.Store.Lists)
        {
            var current = list;
            var left = Row(9);
            left.Children.Add(new Ellipse
            {
                Width = 8, Height = 8, Fill = Paint(CategoryColorKey(current.Id)),
                VerticalAlignment = VerticalAlignment.Center
            });
            var title = Label(current.Title, "InkPrimary", 13.5);
            title.TextTrimming = TextTrimming.CharacterEllipsis;
            left.Children.Add(title);

            var right = Row(4);
            var rename = IconActionButton(LucideIconKind.Pencil, () => ListEditor(current), 14, tip: "重命名");
            rename.Width = 28;
            rename.Height = 28;
            right.Children.Add(rename);

            if (current.Id != "default")
            {
                var del = IconActionButton(LucideIconKind.Trash, () => Confirm("删除分类",
                    $"删除「{current.Title}」并将所属待办移回默认分类？",
                    () => vm.DeleteListAsync(current.Id)), 14, tip: "删除分类", foreground: Paint("RedInk"));
                del.Width = 28;
                del.Height = 28;
                right.Children.Add(del);
            }
            else
            {
                var tag = Label("默认", "InkMuted", 12);
                tag.Margin = new Thickness(6, 0);
                right.Children.Add(tag);
            }

            listRows.Children.Add(new Border
            {
                Background = Paint("BgInput"),
                BorderBrush = Paint("BorderLine"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(12, 6, 8, 6),
                Child = Between(left, right)
            });
        }

        var addBtnContent = Row(6);
        addBtnContent.Children.Add(Icons.Create(LucideIconKind.Plus, 15));
        addBtnContent.Children.Add(Label("新建分类", "InkPrimary", 13));
        var addCat = new Button
        {
            Content = addBtnContent,
            Classes = { "toolbar" },
            HorizontalAlignment = HorizontalAlignment.Left
        };
        addCat.Click += (_, _) => ListEditor(null);

        var currentList = vm.Store.Lists.Single(l => l.Id == vm.CurrentList);
        var transferRow = new WrapPanel { Orientation = Orientation.Horizontal };
        Button TransferBtn(string text, LucideIconKind kind, string? ext)
        {
            var c = Row(6);
            c.Children.Add(Icons.Create(kind, 14, Paint("InkSecondary")));
            c.Children.Add(Label(text, "InkSecondary", 12.5));
            var b = new Button { Content = c, Classes = { "ghost" }, Margin = new Thickness(0, 0, 6, 4) };
            b.Click += (_, _) => { CloseDialog(); _ = Run(() => TransferAsync(ext)); };
            return b;
        }
        transferRow.Children.Add(TransferBtn("导入清单", LucideIconKind.Upload, null));
        transferRow.Children.Add(TransferBtn("备份全部 JSON", LucideIconKind.Download, "json"));
        transferRow.Children.Add(TransferBtn($"导出 {currentList.Title} Markdown", LucideIconKind.Download, "md"));

        var content = new StackPanel
        {
            Spacing = 12,
            Children =
            {
                listRows,
                addCat,
                new Border { Height = 1, Background = Paint("BorderLine") },
                LabeledField("数据导入与导出", transferRow)
            }
        };

        ShowDialog(
            "管理分类",
            LucideIconKind.Folders,
            content,
            "完成",
            () => Task.CompletedTask,
            showCancel: false);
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
