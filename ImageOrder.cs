using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Forms;

internal static class Program
{
    [STAThread]
    private static void Main()
    {
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        Application.Run(new OrderWindow());
    }
}

internal sealed class Rename
{
    internal readonly string Source;
    internal readonly string Target;
    internal string Stage;
    internal string Current;

    internal Rename(string source, string target)
    {
        Source = Current = source;
        Target = target;
    }

    internal static string TargetFor(string path, int number)
    {
        return Path.Combine(Path.GetDirectoryName(path), number + Path.GetExtension(path));
    }

    internal static void Apply(IList<Rename> plan)
    {
        var comparer = StringComparer.OrdinalIgnoreCase;
        var sources = new HashSet<string>(plan.Select(entry => entry.Source), comparer);
        var targets = new HashSet<string>(comparer);
        if (sources.Count != plan.Count)
            throw new IOException("清單包含重複檔案。");

        foreach (var entry in plan)
        {
            if (!File.Exists(entry.Source))
                throw new IOException("找不到圖片：" + entry.Source);
            if (!targets.Add(entry.Target) || Directory.Exists(entry.Target) ||
                (File.Exists(entry.Target) && !sources.Contains(entry.Target)))
                throw new IOException("新檔名已被其他檔案或資料夾使用：" + entry.Target);
        }

        var changes = plan.Where(entry => !comparer.Equals(entry.Source, entry.Target)).ToList();
        try
        {
            // Free every original name before assigning final names, including swaps.
            foreach (var entry in changes)
            {
                entry.Stage = Path.Combine(Path.GetDirectoryName(entry.Source),
                    ".image-order-" + Guid.NewGuid().ToString("N") + ".tmp");
                Move(entry, entry.Stage);
            }
            foreach (var entry in changes)
                Move(entry, entry.Target);
        }
        catch (Exception error)
        {
            foreach (var entry in changes.Where(entry => entry.Current == entry.Target))
                TryMove(entry, entry.Stage);
            foreach (var entry in changes.Where(entry => entry.Current == entry.Stage))
                TryMove(entry, entry.Source);

            var remaining = changes.Where(entry => entry.Current != entry.Source)
                .Select(entry => entry.Source + " ← " + entry.Current).ToArray();
            string recovery = remaining.Length == 0 ? "檔名已回復。" :
                "以下是未能回復的檔案（原始路徑 ← 目前路徑）：" +
                Environment.NewLine + string.Join(Environment.NewLine, remaining);
            throw new IOException(error.Message + Environment.NewLine + recovery, error);
        }
    }

    private static void Move(Rename entry, string destination)
    {
        File.Move(entry.Current, destination);
        entry.Current = destination;
    }

    private static void TryMove(Rename entry, string destination)
    {
        try { Move(entry, destination); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}

internal sealed class OrderWindow : Form
{
    [DllImport("shlwapi.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int StrCmpLogicalW(string left, string right);

    private static readonly HashSet<string> Formats = new HashSet<string>(
        new[] { ".jpg", ".jpeg", ".png", ".gif", ".bmp", ".tif", ".tiff", ".webp",
                ".heic", ".heif", ".avif", ".ico", ".jxl" }, StringComparer.OrdinalIgnoreCase);
    private readonly ListView list = new ListView();
    private readonly ImageList thumbnails = new ImageList();
    private readonly NumericUpDown start = new NumericUpDown();
    private readonly Label status = new Label();
    private readonly Button save;
    private const string RowDragFormat = "ImageOrder.Row";
    private ListViewItem draggedRow;

    internal OrderWindow()
    {
        Text = "圖片排序改名";
        Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
        AutoScaleDimensions = new SizeF(96F, 96F);
        AutoScaleMode = AutoScaleMode.Dpi;
        ClientSize = new Size(920, 625);
        MinimumSize = new Size(640, 435);
        StartPosition = FormStartPosition.CenterScreen;
        Font = new Font("Microsoft JhengHei UI", 10F);
        BackColor = Color.FromArgb(242, 246, 248);
        AllowDrop = true;
        DragEnter += CheckDrag;
        DragDrop += Drop;

        var layout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill, Padding = new Padding(20), ColumnCount = 1, RowCount = 5
        };
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 48));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 31));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 52));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 52));
        Controls.Add(layout);

        layout.Controls.Add(new Label
        {
            Text = "圖片排序改名", Font = new Font(Font.FontFamily, 23F, FontStyle.Bold),
            ForeColor = Color.FromArgb(20, 48, 61), Dock = DockStyle.Fill
        }, 0, 0);
        layout.Controls.Add(new Label
        {
            Text = "將圖片或資料夾拖進視窗，再拖曳清單中的圖片調整順序。",
            Dock = DockStyle.Fill, ForeColor = Color.FromArgb(55, 78, 90)
        }, 0, 1);

        var toolbar = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false };
        toolbar.Controls.Add(MakeButton("加入圖片", ChooseFiles));
        toolbar.Controls.Add(MakeButton("移除選取", RemoveSelected));
        toolbar.Controls.Add(MakeButton("上移", () => Shift(-1), 62));
        toolbar.Controls.Add(MakeButton("下移", () => Shift(1), 62));
        toolbar.Controls.Add(new Label
        {
            Text = "起始編號", AutoSize = true, Margin = new Padding(12, 12, 4, 0)
        });
        start.Maximum = int.MaxValue;
        start.Value = 1;
        start.Width = 83;
        start.Margin = new Padding(3, 8, 0, 0);
        start.ValueChanged += (sender, args) => RefreshPreview();
        toolbar.Controls.Add(start);
        layout.Controls.Add(toolbar, 0, 2);

        using (var screen = Graphics.FromHwnd(IntPtr.Zero))
        {
            thumbnails.ImageSize = new Size(
                Math.Min(256, (int)Math.Round(80 * screen.DpiX / 96F)),
                Math.Min(256, (int)Math.Round(56 * screen.DpiY / 96F)));
        }
        thumbnails.ColorDepth = ColorDepth.Depth32Bit;
        list.Dock = DockStyle.Fill;
        list.View = View.Details;
        list.FullRowSelect = true;
        list.MultiSelect = false;
        list.HideSelection = false;
        list.AllowDrop = true;
        list.SmallImageList = thumbnails;
        list.Columns.Add("目前檔名", 270);
        list.Columns.Add("新檔名", 140);
        list.Columns.Add("所在資料夾", 400);
        list.ItemDrag += (sender, args) =>
        {
            draggedRow = (ListViewItem)args.Item;
            try { list.DoDragDrop(new DataObject(RowDragFormat, "row"), DragDropEffects.Move); }
            finally { draggedRow = null; ClearMark(); }
        };
        list.DragEnter += CheckDrag;
        list.DragOver += TrackDrag;
        list.DragLeave += (sender, args) => ClearMark();
        list.DragDrop += Drop;
        list.KeyDown += (sender, args) =>
        {
            if (args.KeyCode == Keys.Delete) RemoveSelected();
        };
        layout.Controls.Add(list, 0, 3);

        var footer = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2 };
        footer.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        footer.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        status.TextAlign = ContentAlignment.MiddleLeft;
        status.Dock = DockStyle.Fill;
        footer.Controls.Add(status, 0, 0);
        save = MakeButton("確認儲存", Save, 118);
        save.BackColor = Color.FromArgb(0, 101, 105);
        save.ForeColor = Color.White;
        footer.Controls.Add(save, 1, 0);
        layout.Controls.Add(footer, 0, 4);
        RefreshPreview();
    }

    private static Button MakeButton(string caption, Action action, int width = 94)
    {
        var button = new Button
        {
            Text = caption, Width = width, Height = 35, FlatStyle = FlatStyle.Flat,
            BackColor = Color.White, Margin = new Padding(3, 5, 4, 0)
        };
        button.FlatAppearance.BorderColor = Color.FromArgb(157, 177, 185);
        button.Click += (sender, args) => action();
        return button;
    }

    private void ChooseFiles()
    {
        using (var dialog = new OpenFileDialog
        {
            Multiselect = true,
            Filter = "圖片|" + string.Join(";", Formats.Select(format => "*" + format))
        })
            if (dialog.ShowDialog(this) == DialogResult.OK) AddPaths(dialog.FileNames);
    }

    private void CheckDrag(object sender, DragEventArgs args)
    {
        args.Effect = args.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy :
            sender == list && draggedRow != null && args.Data.GetDataPresent(RowDragFormat) ?
            DragDropEffects.Move : DragDropEffects.None;
    }

    private int DropIndex(DragEventArgs args)
    {
        Point point = list.PointToClient(new Point(args.X, args.Y));
        if (list.Items.Count == 0) return 0;
        var row = list.GetItemAt(8, point.Y);
        if (row == null)
            return point.Y < list.Items[0].Bounds.Top ? 0 : list.Items.Count;
        return row.Index + (point.Y >= row.Bounds.Top + row.Bounds.Height / 2 ? 1 : 0);
    }

    private void TrackDrag(object sender, DragEventArgs args)
    {
        CheckDrag(sender, args);
        if (args.Effect != DragDropEffects.Move) return;
        int index = DropIndex(args);
        bool atEnd = index == list.Items.Count;
        list.InsertionMark.Index = atEnd ? index - 1 : index;
        list.InsertionMark.AppearsAfterItem = atEnd;
        list.InsertionMark.Color = Color.Teal;
    }

    private void ClearMark()
    {
        list.InsertionMark.Index = -1;
    }

    private void Drop(object sender, DragEventArgs args)
    {
        ClearMark();
        if (args.Data.GetDataPresent(DataFormats.FileDrop))
            AddPaths((string[])args.Data.GetData(DataFormats.FileDrop));
        else
        {
            var item = draggedRow;
            if (item == null || item.ListView != list) return;
            int index = DropIndex(args);
            Reorder(item, index > item.Index ? index - 1 : index);
        }
    }

    private void AddPaths(IEnumerable<string> paths)
    {
        var files = new List<string>();
        var unreadable = new List<string>();
        foreach (string path in paths)
        {
            try
            {
                if (Directory.Exists(path)) files.AddRange(Directory.GetFiles(path));
                else if (File.Exists(path)) files.Add(path);
            }
            catch (IOException) { unreadable.Add(path); }
            catch (UnauthorizedAccessException) { unreadable.Add(path); }
        }
        var known = new HashSet<string>(list.Items.Cast<ListViewItem>().Select(item => (string)item.Tag),
            StringComparer.OrdinalIgnoreCase);
        var added = files.Where(path => Formats.Contains(Path.GetExtension(path)) && known.Add(path)).ToList();
        added.Sort((left, right) => StrCmpLogicalW(Path.GetFileName(left), Path.GetFileName(right)));
        if (list.Items.Count == 0 && added.Count > 0 &&
            added.Any(path => Path.GetFileNameWithoutExtension(path) == "0"))
            start.Value = 0;

        list.BeginUpdate();
        try
        {
            foreach (string path in added)
            {
                var item = new ListViewItem(Path.GetFileName(path)) { Tag = path };
                item.SubItems.Add("");
                item.SubItems.Add(Path.GetDirectoryName(path));
                using (var thumbnail = GetThumbnail(path, thumbnails.ImageSize))
                {
                    // Give ImageList an owned bitmap for its native image handle.
                    thumbnails.Images.Add(new Bitmap(thumbnail));
                }
                item.ImageIndex = thumbnails.Images.Count - 1;
                list.Items.Add(item);
            }
        }
        finally { list.EndUpdate(); }
        RefreshPreview();
        if (added.Count == 0) status.Text = "沒有加入新圖片，請確認檔案格式或是否已在清單中。";
        if (unreadable.Count > 0)
            MessageBox.Show(this, string.Join(Environment.NewLine, unreadable), "無法讀取資料夾");
    }

    private static Bitmap GetThumbnail(string path, Size size)
    {
        var result = new Bitmap(size.Width, size.Height);
        using (var graphics = Graphics.FromImage(result))
        {
            graphics.Clear(Color.FromArgb(233, 239, 242));
            graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
            graphics.ScaleTransform(size.Width / 80F, size.Height / 56F);
            try
            {
                using (var image = Image.FromFile(path))
                {
                    double ratio = Math.Min(78.0 / image.Width, 54.0 / image.Height);
                    int width = Math.Max(1, (int)(image.Width * ratio));
                    int height = Math.Max(1, (int)(image.Height * ratio));
                    graphics.DrawImage(image, (80 - width) / 2, (56 - height) / 2, width, height);
                }
            }
            catch (Exception error)
            {
                if (!(error is ArgumentException || error is IOException ||
                      error is UnauthorizedAccessException || error is OutOfMemoryException ||
                      error is ExternalException)) throw;
                using (var font = new Font("Segoe UI", 8F))
                using (var format = new StringFormat { Alignment = StringAlignment.Center,
                    LineAlignment = StringAlignment.Center })
                    graphics.DrawString(Path.GetExtension(path).ToUpperInvariant(), font,
                        Brushes.DimGray, new RectangleF(0, 0, 80, 56), format);
            }
        }
        return result;
    }

    private void Shift(int direction)
    {
        if (list.SelectedItems.Count == 0) return;
        var item = list.SelectedItems[0];
        Reorder(item, item.Index + direction);
    }

    private void Reorder(ListViewItem item, int index)
    {
        if (index < 0 || index >= list.Items.Count || index == item.Index) return;
        list.Items.Remove(item);
        list.Items.Insert(index, item);
        item.Selected = item.Focused = true;
        item.EnsureVisible();
        RefreshPreview();
    }

    private void RemoveSelected()
    {
        if (list.SelectedItems.Count == 0) return;
        var item = list.SelectedItems[0];
        int imageIndex = item.ImageIndex;
        list.Items.Remove(item);
        thumbnails.Images.RemoveAt(imageIndex);
        foreach (ListViewItem other in list.Items)
            if (other.ImageIndex > imageIndex) other.ImageIndex--;
        RefreshPreview();
    }

    private void RefreshPreview()
    {
        int number = (int)start.Value;
        bool fits = (long)number + list.Items.Count - 1 <= int.MaxValue;
        bool changed = false;
        foreach (ListViewItem item in list.Items)
        {
            item.SubItems[1].Text = fits ? Path.GetFileName(Rename.TargetFor((string)item.Tag, number++)) : "";
            changed |= item.Text != item.SubItems[1].Text;
        }
        save.Enabled = fits && changed;
        status.Text = !fits ? "編號超出範圍，請降低起始編號。" :
            list.Items.Count + " 張圖片  ·  儲存後會在原資料夾改名";
    }

    private void Save()
    {
        int number = (int)start.Value;
        var plan = list.Items.Cast<ListViewItem>().Select(item =>
        {
            string path = (string)item.Tag;
            return new Rename(path, Rename.TargetFor(path, number++));
        }).ToList();
        int count = plan.Count(entry => entry.Source != entry.Target);
        if (MessageBox.Show(this, "確定要依照預覽更改 " + count + " 個圖片檔名？",
            Text, MessageBoxButtons.OKCancel, MessageBoxIcon.Question,
            MessageBoxDefaultButton.Button2) != DialogResult.OK) return;
        try
        {
            Rename.Apply(plan);
            for (int index = 0; index < plan.Count; index++)
            {
                list.Items[index].Tag = plan[index].Target;
                list.Items[index].Text = Path.GetFileName(plan[index].Target);
            }
            RefreshPreview();
            status.Text = "已更新 " + count + " 個檔名。";
        }
        catch (Exception error)
        {
            MessageBox.Show(this, error.Message, "無法儲存", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) thumbnails.Dispose();
        base.Dispose(disposing);
    }
}
