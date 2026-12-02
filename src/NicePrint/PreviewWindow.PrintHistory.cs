using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Storage;
using Windows.System;

namespace NicePrint;

internal sealed partial class PreviewWindow
{
    private async Task ShowRecentPrintsAsync()
    {
        string root = PrintSnapshots.Root;
        var jobs = Directory.Exists(root)
            ? Directory.EnumerateDirectories(root, "Print-*").OrderByDescending(path => path, StringComparer.Ordinal).Take(30).ToArray()
            : [];
        if (jobs.Length == 0)
        {
            await UpdateDialog("Recent prints", new TextBlock
            {
                Text = "Print a document to see its saved sheet previews here.",
                TextWrapping = TextWrapping.Wrap
            }).ShowAsync();
            return;
        }

        var list = new ListView { SelectionMode = ListViewSelectionMode.Single };
        var sheet = new Image { Stretch = Stretch.Uniform };
        var description = new TextBlock { VerticalAlignment = VerticalAlignment.Center };
        var back = new Button { Content = "Previous" };
        var forward = new Button { Content = "Next" };
        var navigation = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Center };
        navigation.Children.Add(back);
        navigation.Children.Add(description);
        navigation.Children.Add(forward);

        var details = new Grid { RowSpacing = 8 };
        details.RowDefinitions.Add(new RowDefinition());
        details.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        details.Children.Add(sheet);
        Grid.SetRow(navigation, 1);
        details.Children.Add(navigation);

        var panel = new Grid { Width = 470, Height = 390, ColumnSpacing = 12 };
        panel.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(178) });
        panel.ColumnDefinitions.Add(new ColumnDefinition());
        panel.Children.Add(list);
        Grid.SetColumn(details, 1);
        panel.Children.Add(details);
        AutomationProperties.SetName(list, "Recent print jobs");
        AutomationProperties.SetName(sheet, "Saved printed side");

        var jobSides = new List<string[]>();
        foreach (string directory in jobs)
        {
            string[] files = Directory.GetFiles(directory, "Side-*.png");
            if (files.Length == 0)
                continue;
            Array.Sort(files, StringComparer.Ordinal);
            jobSides.Add(files);
            string titlePath = Path.Combine(directory, "title.txt");
            string title = File.Exists(titlePath) ? File.ReadAllText(titlePath) : "Print job";
            string date = Directory.GetCreationTime(directory).ToString("g");

            var thumbnail = new Image { Width = 54, Height = 65, Stretch = Stretch.Uniform };
            var label = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            label.Children.Add(new TextBlock { Text = title, MaxLines = 2, TextWrapping = TextWrapping.Wrap,
                TextTrimming = TextTrimming.CharacterEllipsis });
            label.Children.Add(new TextBlock { Text = date, FontSize = 11 });
            label.Children.Add(new TextBlock { Text = $"{files.Length} side(s)", FontSize = 11 });
            var row = new Grid { ColumnSpacing = 8, Margin = new Thickness(0, 3, 0, 3) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition());
            row.Children.Add(thumbnail);
            Grid.SetColumn(label, 1);
            row.Children.Add(label);
            var item = new ListViewItem { Content = row, HorizontalContentAlignment = HorizontalAlignment.Stretch };
            AutomationProperties.SetName(item, $"{title}, {date}, {files.Length} sides");
            list.Items.Add(item);
            _ = LoadSnapshotImageAsync(thumbnail, files[0], 108);
        }

        if (jobSides.Count == 0)
        {
            await UpdateDialog("Recent prints", new TextBlock { Text = "No saved sheet previews are available." }).ShowAsync();
            return;
        }

        int side = 0;
        async Task ShowSideAsync()
        {
            string[] files = jobSides[list.SelectedIndex];
            back.IsEnabled = side > 0;
            forward.IsEnabled = side + 1 < files.Length;
            description.Text = $"Side {side + 1} of {files.Length}";
            await LoadSnapshotImageAsync(sheet, files[side], 1400);
        }

        list.SelectionChanged += async (_, _) =>
        {
            if (list.SelectedIndex < 0) return;
            side = 0;
            await ShowSideAsync();
        };
        back.Click += async (_, _) => { side--; await ShowSideAsync(); };
        forward.Click += async (_, _) => { side++; await ShowSideAsync(); };
        list.SelectedIndex = 0;

        var dialog = UpdateDialog("Recent prints", panel);
        dialog.SecondaryButtonText = "Open snapshots folder";
        if (await dialog.ShowAsync() == ContentDialogResult.Secondary)
        {
            var folder = await StorageFolder.GetFolderFromPathAsync(root);
            await Launcher.LaunchFolderAsync(folder);
        }
    }

    private static async Task LoadSnapshotImageAsync(Image target, string path, int width)
    {
        var bitmap = new BitmapImage { DecodePixelWidth = width };
        target.Source = bitmap;
        try
        {
            var file = await StorageFile.GetFileFromPathAsync(path);
            using var stream = await file.OpenReadAsync();
            await bitmap.SetSourceAsync(stream);
        }
        catch (Exception error)
        {
            System.Diagnostics.Trace.TraceWarning("Snapshot preview: {0}", error.Message);
        }
    }
}
