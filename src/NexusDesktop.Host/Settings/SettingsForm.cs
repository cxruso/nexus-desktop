using System.Drawing;
using System.Text.Json;
using NexusDesktop.Core.Config;
using NexusDesktop.Core.Logging;
using NexusDesktop.Host.SkyEvents;
using NexusDesktop.Windows.Launching;
using Shortcut = NexusDesktop.Core.Config.Shortcut;

namespace NexusDesktop.Host.Settings;

/// <summary>
/// Settings window (Phase 6, D50, D52). Two kinds of entry on the left:
/// - a screen: its shortcuts, which can be added, removed, renamed, reordered and given an icon; the room lays the
///   icons out by itself, in list order;
/// - the desk keys: a fixed row of keys (left to right) whose action, name and symbol can be changed, or swapped;
/// - the sky events (D89, SkyEventsPanel): applied at once, kept apart from room.json.
/// Save writes room.json (the old file becomes room.json.bak) and reloads the room.
/// </summary>
internal sealed class SettingsForm : Form
{
    static readonly Color Accent = Color.FromArgb(0x1E, 0x9B, 0xFF);
    const int IconPx = 32;
    const string Unused = "Unused";

    sealed class Item
    {
        public Shortcut S;
        public string IconFile;      // a PNG the user picked, copied in on Save
        public bool DefaultIcon;     // the user asked for the normal icon again
    }

    sealed class KeysEntry { public override string ToString() => "Desk keys"; }
    sealed class SkyEntry { public override string ToString() => "Sky events"; }

    /// <summary>One archive drawer's link folder (D53).</summary>
    sealed class DrawerEntry
    {
        public string ObjectId, Name;
        public int Number;
        public List<Item> Items;
        public bool Dirty;
        public override string ToString() => $"Drawer {Number}{(Number == 1 ? " (top)" : "")}{(string.IsNullOrEmpty(Name) ? "" : ": " + Name)}";
    }

    readonly Func<RoomConfig> _config;
    readonly ConfigStore _store;
    readonly string _iconsDir, _customIconsDir, _assetsDir;
    readonly Func<RoomConfig, Task> _apply;
    readonly List<ShortcutScreen> _screens;
    readonly Dictionary<string, List<Item>> _edits = new();     // by surface; only screens opened in this window
    readonly HashSet<string> _dirty = new();
    readonly KeysEntry _keysEntry = new();
    readonly SkyEntry _skyEntry = new();
    readonly SkyEventsPanel _skyPanel;          // null without the sky events (no service)
    readonly Panel _listBox;
    readonly FlowLayoutPanel _buttons;
    List<DeskKey> _keys;                                         // loaded when the keys are first shown
    bool _keysDirty;

    readonly ListBox _screenList = new() { Dock = DockStyle.Fill, IntegralHeight = false, BorderStyle = BorderStyle.None };
    readonly ListView _list = new()
    {
        Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true, HideSelection = false, LabelEdit = true,
        HeaderStyle = ColumnHeaderStyle.Nonclickable, MultiSelect = false, BorderStyle = BorderStyle.FixedSingle,
    };
    readonly ImageList _images = new() { ImageSize = new Size(IconPx, IconPx), ColorDepth = ColorDepth.Depth32Bit };
    readonly Label _status = new() { AutoSize = false, Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft, ForeColor = Color.DimGray };
    readonly Label _listTitle = new() { Text = "Shortcuts", Dock = DockStyle.Top, Height = 24 };
    readonly Label _intro = new() { Dock = DockStyle.Fill, ForeColor = Color.FromArgb(60, 60, 60) };
    readonly Button _save, _close, _bApp, _bFile, _bFolder, _bWeb, _bRoom, _bRename, _bIcon, _bDefIcon, _bUp, _bDown, _bRemove;
    readonly ContextMenuStrip _roomMenu = new();

    public SettingsForm(Func<RoomConfig> config, IEnumerable<(string, string, double, double)> modelScreens, ConfigStore store,
        string iconsDir, string customIconsDir, string assetsDir, Func<RoomConfig, Task> apply, SkyEventService sky = null)
    {
        _config = config; _store = store; _iconsDir = iconsDir; _customIconsDir = customIconsDir; _assetsDir = assetsDir; _apply = apply;
        _screens = ScreenShortcuts.Screens(config(), modelScreens);

        Text = "Nexus Desktop – settings";
        Font = new Font("Segoe UI", 10f);
        BackColor = Color.White;
        StartPosition = FormStartPosition.CenterScreen;
        ClientSize = new Size(900, 680);
        MinimumSize = new Size(760, 680);
        KeyPreview = true;
        ShowInTaskbar = true;

        _list.Columns.Add("Name", 240);
        _list.Columns.Add("Opens", 420);
        _list.SmallImageList = _images;
        _images.Images.Add("", Blank());
        _listTitle.Font = new Font(Font, FontStyle.Bold);

        var root = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 3, RowCount = 3, Padding = new Padding(14) };
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 230));
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 166));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 48));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 50));

        root.Controls.Add(_intro, 0, 0);
        root.SetColumnSpan(_intro, 3);

        var screenBox = new Panel { Dock = DockStyle.Fill, Padding = new Padding(0, 0, 10, 0) };
        var screenFrame = new Panel { Dock = DockStyle.Fill, BorderStyle = BorderStyle.FixedSingle, Padding = new Padding(4) };
        screenFrame.Controls.Add(_screenList);
        screenBox.Controls.Add(screenFrame);
        screenBox.Controls.Add(new Label { Text = "Edit", Dock = DockStyle.Top, Height = 24, Font = new Font(Font, FontStyle.Bold) });
        _screenList.ItemHeight = 26;
        _screenList.DrawMode = DrawMode.OwnerDrawFixed;
        _screenList.DrawItem += DrawScreen;
        root.Controls.Add(screenBox, 0, 1);

        var listBox = _listBox = new Panel { Dock = DockStyle.Fill };
        listBox.Controls.Add(_list);
        listBox.Controls.Add(_listTitle);
        root.Controls.Add(listBox, 1, 1);
        if (sky != null)
        {
            _skyPanel = new SkyEventsPanel(sky) { Visible = false, Report = t => _status.Text = t };
            root.Controls.Add(_skyPanel, 1, 1);
            root.SetColumnSpan(_skyPanel, 2);
        }

        var buttons = _buttons = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, Padding = new Padding(10, 24, 0, 0) };
        Button B(Action onClick, int gapAfter = 0)
        {
            var b = new Button { Width = 150, Height = 32, FlatStyle = FlatStyle.Flat, Margin = new Padding(0, 0, 0, 5 + gapAfter), UseVisualStyleBackColor = false, BackColor = Color.White };
            b.FlatAppearance.BorderColor = Color.FromArgb(200, 200, 200);
            b.Click += (_, _) => { try { onClick(); } catch (Exception ex) { ShowError(ex.Message); } };
            buttons.Controls.Add(b);
            return b;
        }
        _bApp = B(() => Apply(PickApp()));
        _bFile = B(() => Apply(PickFile()));
        _bFolder = B(() => Apply(PickFolder()));
        _bWeb = B(() => Apply(PickWebsite()));
        _bRoom = B(() => { if (DrawerMode) RenameFolder(); else _roomMenu.Show(_bRoom, new Point(0, _bRoom.Height)); });
        _bRoom.Text = "Room action…";
        buttons.SetFlowBreak(_bRoom, false);
        _bRename = B(() => Selected()?.BeginEdit());
        _bRename.Text = "Rename";
        _bIcon = B(ChooseIcon);
        _bDefIcon = B(DefaultIcon);
        _bDefIcon.Text = "Default icon";
        _bUp = B(() => MoveItem(-1)); _bUp.Text = "Move up";
        _bDown = B(() => MoveItem(1)); _bDown.Text = "Move down";
        _bRemove = B(Remove);
        // gaps between the groups
        _bWeb.Margin = _bRoom.Margin = new Padding(0, 0, 0, 19);
        _bDefIcon.Margin = new Padding(0, 0, 0, 19);
        root.Controls.Add(buttons, 2, 1);

        var vps = config().Viewpoints;
        foreach (var vp in vps)
        {
            var s = new Shortcut(string.IsNullOrEmpty(vp.Label) ? vp.Id : vp.Label, ActionTypes.Viewpoint, vp.Id);
            _roomMenu.Items.Add($"Go to {s.Label}", null, (_, _) => Apply(s));
        }
        _roomMenu.Items.Add(new ToolStripSeparator());
        _roomMenu.Items.Add("Lights (next mode)", null, (_, _) => Apply(new Shortcut("Lights", ActionTypes.Lights, "cycle")));
        _roomMenu.Items.Add("Power (Windows' Shut Down dialog)", null, (_, _) => Apply(new Shortcut("Power", ActionTypes.System, "shutdown-dialog")));

        var bottom = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 3, Padding = new Padding(0, 10, 0, 0) };
        bottom.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        bottom.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 120));
        bottom.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 120));
        _save = new Button { Text = "Save", Dock = DockStyle.Fill, FlatStyle = FlatStyle.Flat, BackColor = Accent, ForeColor = Color.White, Margin = new Padding(6, 0, 0, 0) };
        _save.FlatAppearance.BorderSize = 0;
        _save.Click += async (_, _) => await SaveAsync();
        _close = new Button { Text = "Close", Dock = DockStyle.Fill, FlatStyle = FlatStyle.Flat, BackColor = Color.White, Margin = new Padding(6, 0, 0, 0) };
        _close.FlatAppearance.BorderColor = Color.FromArgb(200, 200, 200);
        _close.Click += (_, _) => Close();
        bottom.Controls.Add(_status, 0, 0);
        bottom.Controls.Add(_save, 1, 0);
        bottom.Controls.Add(_close, 2, 0);
        root.Controls.Add(bottom, 0, 2);
        root.SetColumnSpan(bottom, 3);
        Controls.Add(root);

        foreach (var s in _screens) _screenList.Items.Add(s);
        int n = 0;
        foreach (var d in DrawerFolders.Get(config()))
            _screenList.Items.Add(new DrawerEntry { ObjectId = d.ObjectId, Name = d.Name, Number = ++n, Items = d.Links.Select(l => new Item { S = l }).ToList() });
        if (DeskKeys.Get(config()).Count > 0) _screenList.Items.Add(_keysEntry);
        if (_skyPanel != null) _screenList.Items.Add(_skyEntry);
        _screenList.SelectedIndexChanged += (_, _) => ShowScreen();
        _list.SelectedIndexChanged += (_, _) => UpdateButtons();
        _list.AfterLabelEdit += Renamed;
        _list.DoubleClick += (_, _) => Selected()?.BeginEdit();
        _list.KeyDown += (_, e) => { if (e.KeyCode == Keys.Delete) Remove(); else if (e.KeyCode == Keys.F2) Selected()?.BeginEdit(); };
        KeyDown += (_, e) => { if (e.KeyCode == Keys.Escape && !_list.Focused) Close(); };
        FormClosing += OnClosing;
        void FitColumns() => _list.Columns[1].Width = Math.Max(120, _list.ClientSize.Width - _list.Columns[0].Width - SystemInformation.VerticalScrollBarWidth - 4);
        _list.Resize += (_, _) => FitColumns();
        Shown += (_, _) => FitColumns();

        if (_screenList.Items.Count > 0) _screenList.SelectedIndex = 0;
        else _status.Text = "Nothing to edit: no screens or keys were found.";
        UpdateButtons();
    }

    bool KeysMode => _screenList.SelectedItem is KeysEntry;
    bool SkyMode => _screenList.SelectedItem is SkyEntry;
    DrawerEntry Drawer => _screenList.SelectedItem as DrawerEntry;
    bool DrawerMode => Drawer != null;
    ShortcutScreen Screen => _screenList.SelectedItem as ShortcutScreen;
    List<Item> Items => Screen != null ? _edits[Screen.Surface] : Drawer?.Items;
    ListViewItem Selected() => _list.SelectedItems.Count > 0 ? _list.SelectedItems[0] : null;
    int Count => KeysMode ? _keys.Count : Items?.Count ?? 0;
    bool Dirty => _dirty.Count > 0 || _keysDirty || _screenList.Items.OfType<DrawerEntry>().Any(d => d.Dirty);

    void DrawScreen(object sender, DrawItemEventArgs e)
    {
        if (e.Index < 0) return;
        bool sel = (e.State & DrawItemState.Selected) != 0;
        using (var bg = new SolidBrush(sel ? Color.FromArgb(0xE6, 0xF3, 0xFF) : Color.White)) e.Graphics.FillRectangle(bg, e.Bounds);
        if (sel) using (var bar = new SolidBrush(Accent)) e.Graphics.FillRectangle(bar, e.Bounds.X, e.Bounds.Y + 3, 3, e.Bounds.Height - 6);
        var entry = _screenList.Items[e.Index];
        bool dirty = entry is ShortcutScreen s ? _dirty.Contains(s.Surface) : entry is DrawerEntry d ? d.Dirty : _keysDirty;
        var text = entry + (dirty ? "  •" : "");
        TextRenderer.DrawText(e.Graphics, text, Font, new Rectangle(e.Bounds.X + 10, e.Bounds.Y, e.Bounds.Width - 10, e.Bounds.Height),
            Color.Black, TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
    }

    void ShowScreen()
    {
        bool sky = SkyMode;
        _listBox.Visible = _buttons.Visible = !sky;
        if (_skyPanel != null) _skyPanel.Visible = sky;
        if (sky)
        {
            _intro.Text = "The rare events in the sky outside the window. Changes here apply at once (no Save needed).\nA showcase is one you start yourself; it never changes when the next natural one comes.";
            _list.Items.Clear();
            UpdateButtons();
            return;
        }
        if (KeysMode)
        {
            _keys ??= DeskKeys.Get(_config());
            _intro.Text = "The command desk's keys, left to right. Give a key something to open and a symbol for its cap;\nMove up / down swaps two keys. Double-click a name to rename it.";
            _listTitle.Text = "Desk keys";
            _list.Columns[0].Text = "Key"; _list.Columns[1].Text = "Does";
            _bApp.Text = "Set to app…"; _bFile.Text = "Set to file…"; _bFolder.Text = "Set to folder…"; _bWeb.Text = "Set to website…";
            _bIcon.Text = "Choose symbol…"; _bRemove.Text = "Clear key";
            _bRoom.Text = "Room action…";
            _bRoom.Visible = true; _bDefIcon.Visible = false;
        }
        else if (DrawerMode)
        {
            _intro.Text = "Links in this drawer's folder. In the room, click the drawer to open the list; its × closes it.\nDouble-click a name to rename it.";
            _listTitle.Text = "Links";
            _list.Columns[0].Text = "Name"; _list.Columns[1].Text = "Opens";
            _bApp.Text = "Add app…"; _bFile.Text = "Add file…"; _bFolder.Text = "Add folder…"; _bWeb.Text = "Add website…";
            _bIcon.Text = "Edit address…"; _bRemove.Text = "Remove";
            _bRoom.Text = "Folder name…";
            _bRoom.Visible = true; _bDefIcon.Visible = false;
        }
        else
        {
            var screen = Screen;
            if (screen == null) return;
            if (!_edits.ContainsKey(screen.Surface))
                _edits[screen.Surface] = ScreenShortcuts.Get(_config(), screen).Select(s => new Item { S = s }).ToList();
            _intro.Text = "Shortcuts on the room's screens. The room arranges the icons by itself, in this order.\nDouble-click a name to rename it.";
            _listTitle.Text = "Shortcuts";
            _list.Columns[0].Text = "Shortcut"; _list.Columns[1].Text = "Opens";
            _bApp.Text = "Add app…"; _bFile.Text = "Add file…"; _bFolder.Text = "Add folder…"; _bWeb.Text = "Add website…";
            _bIcon.Text = "Choose icon…"; _bRemove.Text = "Remove";
            _bRoom.Visible = false; _bDefIcon.Visible = true;
        }
        Fill();
    }

    void Fill(int select = -1)
    {
        _list.BeginUpdate();
        _list.Items.Clear();
        if (KeysMode)
            foreach (var k in _keys)
                _list.Items.Add(new ListViewItem(new[] { k.Label, k.Action == null ? "Nothing" : Describe(k.Action) }) { ImageKey = SymbolKey(k.Symbol), Tag = k });
        else
            foreach (var it in Items)
                _list.Items.Add(new ListViewItem(new[] { it.S.Label, Describe(it.S) }) { ImageKey = DrawerMode ? "" : IconKey(it), Tag = it });
        _list.EndUpdate();
        if (select >= 0 && select < _list.Items.Count) { _list.Items[select].Selected = true; _list.Items[select].EnsureVisible(); }
        UpdateButtons();
    }

    static string Describe(Shortcut s) => s.Type switch
    {
        ActionTypes.App => $"App: {s.Target}",
        ActionTypes.Url => s.Target,
        ActionTypes.Viewpoint => $"Go to {s.Label}",
        ActionTypes.Lights => "Lights: next mode",
        ActionTypes.System => "Windows' Shut Down dialog",
        _ => Environment.ExpandEnvironmentVariables(s.Target) + (string.IsNullOrEmpty(s.Args) ? "" : " " + s.Args),
    };

    void UpdateButtons()
    {
        bool any = Selected() != null;
        // on a screen, adding needs no selection; on the keys, everything acts on the selected key
        foreach (var b in new[] { _bApp, _bFile, _bFolder, _bWeb }) b.Enabled = KeysMode ? any : Items != null;
        foreach (var b in new[] { _bRoom, _bRename, _bIcon, _bDefIcon, _bUp, _bDown, _bRemove }) b.Enabled = any;
        if (DrawerMode) _bRoom.Enabled = true;   // the folder's name needs no selected link
        _save.Enabled = Dirty;
        _save.BackColor = _save.Enabled ? Accent : Color.FromArgb(0xB8, 0xDC, 0xFF);
        _status.Text = Dirty ? "Unsaved changes" : _status.Text == "Unsaved changes" ? "" : _status.Text;
    }

    void Changed(int select)
    {
        if (KeysMode) _keysDirty = true; else if (DrawerMode) Drawer.Dirty = true; else _dirty.Add(Screen.Surface);
        _status.Text = "Unsaved changes";
        Fill(select);
        _screenList.Invalidate();
    }

    // ---- icons for the list (the room's own icon where there is one, else Windows' icon, else blank) ----

    string IconKey(Item it)
    {
        string key, file = null;
        if (it.IconFile != null) { key = "pick:" + it.IconFile; file = it.IconFile; }
        else if (!it.DefaultIcon && it.S.ActionId != null && File.Exists(Path.Combine(_iconsDir, it.S.ActionId + ".png")))
        { key = "room:" + it.S.ActionId; file = Path.Combine(_iconsDir, it.S.ActionId + ".png"); }
        else
        {
            var shell = IconCache.ShellItemFor(new ActionDef { Type = it.S.Type, Target = it.S.Target });
            if (shell == null) return "";
            key = "shell:" + shell;
            if (!_images.Images.ContainsKey(key))
            {
                var tmp = Path.Combine(Path.GetTempPath(), $"nexus-icon-{Guid.NewGuid():N}.png");
                try { if (ShellIcons.SavePng(shell, 64, tmp)) _images.Images.Add(key, LoadScaled(tmp, IconPx)); else return ""; }
                catch { return ""; }
                finally { try { File.Delete(tmp); } catch { } }
            }
            return key;
        }
        if (!_images.Images.ContainsKey(key))
        {
            try { _images.Images.Add(key, LoadScaled(file, IconPx)); } catch { return ""; }
        }
        return key;
    }

    string SymbolKey(string symbol)
    {
        if (symbol == null) return "";
        var key = "sym:" + symbol;
        if (_images.Images.ContainsKey(key)) return key;
        var file = Path.Combine(_assetsDir, symbol);
        if (!File.Exists(file)) return "";
        try { _images.Images.Add(key, LoadScaled(file, IconPx)); return key; } catch { return ""; }
    }

    internal static Bitmap LoadScaled(string file, int px)
    {
        using var src = new Bitmap(new MemoryStream(File.ReadAllBytes(file)));   // not locking the file
        var b = new Bitmap(px, px);
        using var g = Graphics.FromImage(b);
        g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
        // the pack's icons are white line art: put them on a dark square so they show on the white list
        if (IsLight(src)) using (var bg = new SolidBrush(Color.FromArgb(24, 28, 36))) g.FillRectangle(bg, 0, 0, px, px);
        int pad = Math.Max(1, px / 16);
        g.DrawImage(src, pad, pad, px - 2 * pad, px - 2 * pad);
        return b;
    }

    static bool IsLight(Bitmap b)
    {
        // mostly transparent with bright opaque pixels: white-on-transparent art
        long n = 0, bright = 0;
        for (int y = 0; y < b.Height; y += Math.Max(1, b.Height / 32))
            for (int x = 0; x < b.Width; x += Math.Max(1, b.Width / 32))
            {
                var c = b.GetPixel(x, y);
                if (c.A < 128) continue;
                n++;
                if (c.R > 200 && c.G > 200 && c.B > 200) bright++;
            }
        return n > 0 && bright > n * 0.6;
    }

    static Bitmap Blank() => new(IconPx, IconPx);

    // ---- choosing what something opens ----

    Shortcut PickApp()
    {
        Cursor = Cursors.WaitCursor;
        List<string> names;
        try { names = AppsFolder.Names(); } finally { Cursor = Cursors.Default; }
        if (names.Count == 0) { ShowError("The Start menu's app list could not be read."); return null; }
        var name = AppPicker.Pick(this, names);
        return name == null ? null : new Shortcut(name, ActionTypes.App, name);
    }

    Shortcut PickFile()
    {
        using var d = new OpenFileDialog { Title = "Choose a file or program", Filter = "All files|*.*|Programs|*.exe", CheckFileExists = true };
        if (d.ShowDialog(this) != DialogResult.OK) return null;
        bool exe = string.Equals(Path.GetExtension(d.FileName), ".exe", StringComparison.OrdinalIgnoreCase);
        return new Shortcut(Path.GetFileNameWithoutExtension(d.FileName), exe ? ActionTypes.Launch : ActionTypes.Open, Portable(d.FileName));
    }

    Shortcut PickFolder()
    {
        using var d = new FolderBrowserDialog { Description = "Choose a folder", UseDescriptionForTitle = true };
        if (d.ShowDialog(this) != DialogResult.OK) return null;
        var name = Path.GetFileName(d.SelectedPath.TrimEnd('\\'));
        return new Shortcut(string.IsNullOrEmpty(name) ? d.SelectedPath : name, ActionTypes.Open, Portable(d.SelectedPath));
    }

    Shortcut PickWebsite()
    {
        var r = WebsiteDialog.Ask(this);
        return r == null ? null : new Shortcut(r.Value.Name, ActionTypes.Url, r.Value.Url);
    }

    /// <summary>On a screen: add a shortcut. On the keys: the selected key now does this (its symbol stays).</summary>
    void Apply(Shortcut s)
    {
        if (s == null) return;
        if (KeysMode)
        {
            var sel = Selected();
            if (sel == null) return;
            int i = sel.Index;
            _keys[i] = _keys[i] with { Label = s.Label.Length > 64 ? s.Label[..64] : s.Label, Action = s };
            Changed(i);
            _status.Text = "Unsaved changes. Choose a symbol to match, if the key's old one doesn't fit.";
            return;
        }
        if (Items == null) return;
        if (DrawerMode && Items.Count >= DrawerFolders.MaxLinks) { ShowError($"A folder can hold {DrawerFolders.MaxLinks} links."); return; }
        Items.Add(new Item { S = s });
        Changed(Items.Count - 1);
    }

    void RenameFolder()
    {
        var d = Drawer;
        if (d == null) return;
        var name = TextPrompt.Ask(this, "Folder name", "The name shown at the top of the drawer's list (e.g. School):", d.Name);
        if (name == null) return;
        name = name.Trim();
        if (name.Length > 64) { ShowError("A folder name can have at most 64 characters."); return; }
        d.Name = name;
        Changed(Selected()?.Index ?? -1);
    }

    void EditAddress()
    {
        var sel = Selected();
        if (sel == null) return;
        var it = (Item)sel.Tag;
        if (it.S.Type != ActionTypes.Url) { ShowError("Only website addresses can be edited here. Remove this link and add it again to change it."); return; }
        var r = WebsiteDialog.Ask(this, it.S.Label, it.S.Target);
        if (r == null) return;
        it.S = it.S with { Label = r.Value.Name, Target = r.Value.Url, ActionId = null };
        Changed(sel.Index);
    }

    /// <summary>Paths under the user's profile are stored as %USERPROFILE%\..., like the default room's.</summary>
    static string Portable(string path)
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return path.StartsWith(home + "\\", StringComparison.OrdinalIgnoreCase) ? "%USERPROFILE%" + path[home.Length..] : path;
    }

    // ---- editing ----

    void Renamed(object sender, LabelEditEventArgs e)
    {
        if (e.Label == null) return;   // cancelled
        var name = e.Label.Trim();
        e.CancelEdit = true;   // Fill() shows the new name
        if (name.Length == 0 || name.Length > 64) { ShowError("A name needs 1 to 64 characters."); return; }
        if (KeysMode) _keys[e.Item] = _keys[e.Item] with { Label = name };
        else { var it = Items[e.Item]; it.S = it.S with { Label = name }; }
        BeginInvoke(() => Changed(e.Item));
    }

    void ChooseIcon()
    {
        var sel = Selected();
        if (sel == null) return;
        if (DrawerMode) { EditAddress(); return; }
        if (KeysMode)
        {
            var symbols = Directory.Exists(_assetsDir)
                ? Directory.GetFiles(_assetsDir, "icon-*.png").Select(Path.GetFileName).Where(DeskKeys.IsSymbolName).OrderBy(n => n).ToList()
                : new List<string>();
            if (symbols.Count == 0) { ShowError("The assets folder has no icon-*.png symbols."); return; }
            var pick = SymbolPicker.Pick(this, _assetsDir, symbols, _keys[sel.Index].Symbol);
            if (pick == null) return;
            _keys[sel.Index] = _keys[sel.Index] with { Symbol = pick };
            Changed(sel.Index);
            return;
        }
        using var d = new OpenFileDialog { Title = "Choose an icon (PNG, square, up to 4 MB)", Filter = "PNG images|*.png" };
        if (d.ShowDialog(this) != DialogResult.OK) return;
        if (!IconCache.IsUsablePng(d.FileName, out var problem)) { ShowError($"That file can't be used: {problem}."); return; }
        var it = (Item)sel.Tag;
        it.IconFile = d.FileName; it.DefaultIcon = false;
        Changed(sel.Index);
    }

    void DefaultIcon()
    {
        var sel = Selected();
        if (sel == null || KeysMode) return;
        var it = (Item)sel.Tag;
        it.IconFile = null; it.DefaultIcon = true;
        Changed(sel.Index);
    }

    void MoveItem(int by)
    {
        var sel = Selected();
        if (sel == null) return;
        int i = sel.Index, j = i + by;
        if (j < 0 || j >= Count) return;
        if (KeysMode) (_keys[i], _keys[j]) = (_keys[j] with { Index = i }, _keys[i] with { Index = j });   // the keys stay put; what they do swaps
        else (Items[i], Items[j]) = (Items[j], Items[i]);
        Changed(j);
    }

    void Remove()
    {
        var sel = Selected();
        if (sel == null) return;
        int i = sel.Index;
        if (KeysMode)
        {
            _keys[i] = _keys[i] with { Label = Unused, Symbol = null, Action = null };
            Changed(i);
            return;
        }
        Items.RemoveAt(i);
        Changed(Math.Min(i, Items.Count - 1));
    }

    // ---- saving ----

    async Task SaveAsync()
    {
        if (!Dirty) return;
        _save.Enabled = false;
        try
        {
            // edit a copy, so a refused save leaves the running config as it was
            var c = JsonSerializer.Deserialize<RoomConfig>(JsonSerializer.Serialize(_config(), ConfigStore.Json), ConfigStore.Json);
            var icons = new List<(string ActionId, Item It)>();
            foreach (var screen in _screens.Where(s => _dirty.Contains(s.Surface)))
            {
                var items = _edits[screen.Surface];
                var ids = ScreenShortcuts.Set(c, screen, items.Select(i => i.S).ToList());
                for (int i = 0; i < items.Count; i++) icons.Add((ids[i], items[i]));
            }
            if (_keysDirty) DeskKeys.Set(c, _keys);
            var drawers = _screenList.Items.OfType<DrawerEntry>().Where(d => d.Dirty).ToList();
            foreach (var d in drawers) DrawerFolders.Set(c, d.ObjectId, d.Name, d.Items.Select(i => i.S).ToList());
            _store.Save(c);   // validates; the previous room.json becomes room.json.bak

            Directory.CreateDirectory(_customIconsDir);
            foreach (var (id, it) in icons)
            {
                var dest = Path.Combine(_customIconsDir, id + ".png");
                if (it.IconFile != null) File.Copy(it.IconFile, dest, true);
                else if (it.DefaultIcon && File.Exists(dest)) File.Delete(dest);
            }
            Log.Info($"settings: saved {_dirty.Count} screen(s){(_keysDirty ? ", the desk keys" : "")}{(drawers.Count > 0 ? $", {drawers.Count} drawer(s)" : "")}");

            // the saved ids become the items' own, so further edits reuse them
            foreach (var (id, it) in icons) { it.S = it.S with { ActionId = id }; it.IconFile = null; it.DefaultIcon = false; }
            if (_keysDirty) _keys = DeskKeys.Get(c);
            var saved = DrawerFolders.Get(c);
            foreach (var d in drawers)
            {
                d.Items = saved.First(x => x.ObjectId == d.ObjectId).Links.Select(l => new Item { S = l }).ToList();
                d.Dirty = false;
            }
            _dirty.Clear(); _keysDirty = false;
            _status.Text = "Saved. The room is reloading…";
            _screenList.Invalidate();
            await _apply(c);
            _images.Images.Clear(); _images.Images.Add("", Blank());   // icons may have changed
            Fill(_list.SelectedIndices.Count > 0 ? _list.SelectedIndices[0] : -1);
            _status.Text = "Saved.";
        }
        catch (Exception ex)
        {
            Log.Warn($"settings: save failed: {ex.Message}");
            ShowError("Not saved: " + ex.Message);
        }
        finally { UpdateButtons(); }
    }

    void OnClosing(object sender, FormClosingEventArgs e)
    {
        if (!Dirty) return;
        var r = MessageBox.Show(this, "Save your changes before closing?", "Nexus Desktop", MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question);
        if (r == DialogResult.Cancel) { e.Cancel = true; return; }
        if (r == DialogResult.Yes) { e.Cancel = true; _ = SaveThenClose(); }
    }

    async Task SaveThenClose()
    {
        await SaveAsync();
        if (!Dirty) Close();
    }

    void ShowError(string text) => MessageBox.Show(this, text, "Nexus Desktop", MessageBoxButtons.OK, MessageBoxIcon.Warning);

    /// <summary>For the --dev control pipe: the window drawn to a PNG (no screen capture).</summary>
    public void SaveImage(string path)
    {
        using var b = new Bitmap(Width, Height);
        DrawToBitmap(b, new Rectangle(0, 0, Width, Height));
        b.Save(path, System.Drawing.Imaging.ImageFormat.Png);
    }

    /// <summary>For the --dev control pipe: select an entry on the left by index (the keys are last).</summary>
    public void SelectScreen(int i) { if (i >= 0 && i < _screenList.Items.Count) _screenList.SelectedIndex = i; }

    /// <summary>For the --dev control pipe: select a row of the list.</summary>
    public void SelectRow(int i) { if (i >= 0 && i < _list.Items.Count) { _list.Items[i].Selected = true; _list.Items[i].Focused = true; } }
}

/// <summary>Picks a key symbol from the assets folder's icon-*.png, shown as they look: white on a dark tile.</summary>
internal static class SymbolPicker
{
    public static string Pick(IWin32Window owner, string assetsDir, List<string> symbols, string current)
    {
        const int Tile = 64;
        using var f = new Form
        {
            Text = "Choose a symbol", Font = new Font("Segoe UI", 9f), BackColor = Color.White, StartPosition = FormStartPosition.CenterParent,
            ClientSize = new Size(640, 480), MinimizeBox = false, MaximizeBox = false, ShowInTaskbar = false, FormBorderStyle = FormBorderStyle.SizableToolWindow,
            KeyPreview = true,
        };
        var grid = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoScroll = true, Padding = new Padding(10) };
        string result = null;
        var images = new List<Image>();
        foreach (var name in symbols)
        {
            Image img;
            try { img = SettingsForm.LoadScaled(Path.Combine(assetsDir, name), Tile); } catch { continue; }
            images.Add(img);
            var label = name.StartsWith("icon-") ? name[5..^4] : name[..^4];
            var b = new Button
            {
                Width = 96, Height = 98, Image = img, Text = label, TextImageRelation = TextImageRelation.ImageAboveText,
                FlatStyle = FlatStyle.Flat, BackColor = Color.White, Margin = new Padding(4), Tag = name,
            };
            b.FlatAppearance.BorderColor = name == current ? Color.FromArgb(0x1E, 0x9B, 0xFF) : Color.FromArgb(220, 220, 220);
            b.FlatAppearance.BorderSize = name == current ? 2 : 1;
            b.Click += (_, _) => { result = name; f.DialogResult = DialogResult.OK; };
            grid.Controls.Add(b);
        }
        f.Controls.Add(grid);
        f.KeyDown += (_, e) => { if (e.KeyCode == Keys.Escape) f.Close(); };
        try { f.ShowDialog(owner); }
        finally { foreach (var i in images) i.Dispose(); }
        return result;
    }
}

/// <summary>Picks one Start-menu app, with a filter box.</summary>
internal static class AppPicker
{
    public static string Pick(IWin32Window owner, List<string> names)
    {
        using var f = new Form
        {
            Text = "Add an app", Font = new Font("Segoe UI", 10f), BackColor = Color.White, StartPosition = FormStartPosition.CenterParent,
            ClientSize = new Size(420, 520), MinimizeBox = false, MaximizeBox = false, ShowInTaskbar = false, FormBorderStyle = FormBorderStyle.SizableToolWindow,
        };
        var filter = new TextBox { Dock = DockStyle.Top, PlaceholderText = "Type to filter…" };
        var list = new ListBox { Dock = DockStyle.Fill, IntegralHeight = false };
        var ok = new Button { Text = "Add", Dock = DockStyle.Bottom, Height = 36, DialogResult = DialogResult.OK, FlatStyle = FlatStyle.Flat, BackColor = Color.FromArgb(0x1E, 0x9B, 0xFF), ForeColor = Color.White };
        ok.FlatAppearance.BorderSize = 0;
        void Refill()
        {
            var q = filter.Text.Trim();
            list.BeginUpdate(); list.Items.Clear();
            foreach (var n in names.Where(n => q.Length == 0 || n.Contains(q, StringComparison.CurrentCultureIgnoreCase))) list.Items.Add(n);
            list.EndUpdate();
            if (list.Items.Count > 0) list.SelectedIndex = 0;
        }
        filter.TextChanged += (_, _) => Refill();
        filter.KeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.Down && list.SelectedIndex < list.Items.Count - 1) { list.SelectedIndex++; e.Handled = true; }
            if (e.KeyCode == Keys.Up && list.SelectedIndex > 0) { list.SelectedIndex--; e.Handled = true; }
        };
        list.DoubleClick += (_, _) => { if (list.SelectedItem != null) { f.DialogResult = DialogResult.OK; f.Close(); } };
        var pad = new Panel { Dock = DockStyle.Fill, Padding = new Padding(10) };
        pad.Controls.Add(list);
        pad.Controls.Add(new Panel { Dock = DockStyle.Top, Height = 8 });
        pad.Controls.Add(filter);
        pad.Controls.Add(ok);
        f.Controls.Add(pad);
        f.AcceptButton = ok;
        f.KeyPreview = true;
        f.KeyDown += (_, e) => { if (e.KeyCode == Keys.Escape) f.Close(); };
        f.Shown += (_, _) => filter.Focus();
        Refill();
        return f.ShowDialog(owner) == DialogResult.OK ? list.SelectedItem as string : null;
    }
}

/// <summary>Asks for a website's name and address (http or https only).</summary>
internal static class WebsiteDialog
{
    public static (string Name, string Url)? Ask(IWin32Window owner, string name0 = null, string url0 = null)
    {
        using var f = new Form
        {
            Text = url0 == null ? "Add a website" : "Edit a website", Font = new Font("Segoe UI", 10f), BackColor = Color.White, StartPosition = FormStartPosition.CenterParent,
            ClientSize = new Size(440, 190), FormBorderStyle = FormBorderStyle.FixedDialog, MinimizeBox = false, MaximizeBox = false, ShowInTaskbar = false,
        };
        var name = new TextBox { Left = 16, Top = 36, Width = 408 };
        var url = new TextBox { Left = 16, Top = 96, Width = 408, PlaceholderText = "https://" };
        name.Text = name0 ?? ""; url.Text = url0 ?? "";
        var ok = new Button { Text = url0 == null ? "Add" : "OK", Left = 304, Top = 140, Width = 120, Height = 34, FlatStyle = FlatStyle.Flat, BackColor = Color.FromArgb(0x1E, 0x9B, 0xFF), ForeColor = Color.White };
        ok.FlatAppearance.BorderSize = 0;
        f.Controls.AddRange(new Control[]
        {
            new Label { Text = "Name", Left = 16, Top = 12, AutoSize = true }, name,
            new Label { Text = "Address", Left = 16, Top = 72, AutoSize = true }, url, ok,
        });
        (string, string)? result = null;
        ok.Click += (_, _) =>
        {
            var u = url.Text.Trim();
            if (!u.Contains("://")) u = "https://" + u;
            if (!Uri.TryCreate(u, UriKind.Absolute, out var uri) || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) || string.IsNullOrEmpty(uri.Host))
            { MessageBox.Show(f, "Enter a web address, like https://example.com/.", "Nexus Desktop"); return; }
            var n = name.Text.Trim();
            if (n.Length == 0) n = uri.Host.StartsWith("www.") ? uri.Host[4..] : uri.Host;
            if (n.Length > 64) n = n[..64];
            result = (n, uri.ToString());
            f.DialogResult = DialogResult.OK;
        };
        f.AcceptButton = ok;
        f.KeyPreview = true;
        f.KeyDown += (_, e) => { if (e.KeyCode == Keys.Escape) f.Close(); };
        f.ShowDialog(owner);
        return result;
    }
}

/// <summary>Asks for one line of text.</summary>
internal static class TextPrompt
{
    public static string Ask(IWin32Window owner, string title, string prompt, string value)
    {
        using var f = new Form
        {
            Text = title, Font = new Font("Segoe UI", 10f), BackColor = Color.White, StartPosition = FormStartPosition.CenterParent,
            ClientSize = new Size(440, 140), FormBorderStyle = FormBorderStyle.FixedDialog, MinimizeBox = false, MaximizeBox = false,
            ShowInTaskbar = false, KeyPreview = true,
        };
        var box = new TextBox { Left = 16, Top = 44, Width = 408, Text = value ?? "" };
        var ok = new Button { Text = "OK", Left = 304, Top = 90, Width = 120, Height = 34, FlatStyle = FlatStyle.Flat, BackColor = Color.FromArgb(0x1E, 0x9B, 0xFF), ForeColor = Color.White, DialogResult = DialogResult.OK };
        ok.FlatAppearance.BorderSize = 0;
        f.Controls.AddRange(new Control[] { new Label { Text = prompt, Left = 16, Top = 14, AutoSize = true }, box, ok });
        f.AcceptButton = ok;
        f.KeyDown += (_, e) => { if (e.KeyCode == Keys.Escape) f.Close(); };
        return f.ShowDialog(owner) == DialogResult.OK ? box.Text : null;
    }
}