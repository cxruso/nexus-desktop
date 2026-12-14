using System.Drawing;
using System.Globalization;
using NexusDesktop.Core.SkyEvents;
using NexusDesktop.Host.SkyEvents;

namespace NexusDesktop.Host.Settings;

/// <summary>
/// The settings window's "Sky events" page (Phase 6, D84/D89): what runs, natural events on or off and how far apart
/// (D96), whether a showcase
/// skips the lead-in, a showcase from a seed with any of the choices a random event makes (star, path, jets, flare,
/// afterglow, blast), and the recent events with their seeds and choices so a good one can be replayed (double-click: into the
/// boxes, to change one). Kept in sky-events.json, not room.json: every change applies at once, without the Save
/// button and without reloading the room.
/// </summary>
internal sealed class SkyEventsPanel : UserControl
{
    static readonly Color Accent = Color.FromArgb(0x1E, 0x9B, 0xFF);
    static readonly (string Label, string Value)[] JetChoices =
        [("The seed decides", null), ("None", "off"), ("Tilted across the window", "tilted"), ("Along the disc's axis", "aligned"), ("Towards the ship", "facing")];
    static readonly (string Label, string Value)[] StarChoices =
        [("The seed decides", null), ("Red dwarf (M)", "M"), ("Orange dwarf (K)", "K"), ("Yellow, like the Sun (G)", "G"), ("White (F/A)", "F/A"),
         ("Blue-white (B)", "B"), ("Hot blue (O)", "O"), ("Wolf-Rayet", "WR"), ("Red giant", "giant")];
    static readonly (string Label, string Value)[] FlareChoices = [("The seed decides", null), ("Fainter", "faint"), ("Brighter", "bright")];
    static readonly (string Label, string Value)[] AfterglowChoices = [("The seed decides", null), ("Short (5-10 min)", "short"), ("Long (20-30 min)", "long")];
    static readonly (string Label, string Value)[] BlastChoices = [("The seed decides", null), ("Normal", "normal"), ("The big one (1 in 10)", "big")];
    static readonly (string Label, string Value)[] FromChoices =
        [("The seed decides", null), ("From the left", "left"), ("From the right", "right"), ("From the top", "above"), ("From the bottom", "below")];

    readonly SkyEventService _sky;
    readonly Label _status = new() { AutoSize = false, Dock = DockStyle.Top, Height = 34, Font = new Font("Segoe UI", 10.5f, FontStyle.Bold) };
    readonly CheckBox _natural = new() { AutoSize = true, Text = "Natural events" };
    readonly CheckBox _skip = new() { AutoSize = true, Text = "A showcase skips the lead-in" };
    readonly NumericUpDown _gapMin = GapBox(), _gapMax = GapBox();
    // applied a moment after the last change, so clicking an arrow through several values draws the wait once
    readonly System.Windows.Forms.Timer _gapApply = new() { Interval = 800 };
    readonly TextBox _seed = new() { Width = 130, PlaceholderText = "new seed" };
    readonly ComboBox _jets = new() { Width = 200, DropDownStyle = ComboBoxStyle.DropDownList };
    readonly ComboBox _kind = new() { Width = 200, DropDownStyle = ComboBoxStyle.DropDownList };
    readonly ComboBox _flare = new() { Width = 200, DropDownStyle = ComboBoxStyle.DropDownList };
    readonly ComboBox _afterglow = new() { Width = 200, DropDownStyle = ComboBoxStyle.DropDownList };
    readonly ComboBox _blast = new() { Width = 200, DropDownStyle = ComboBoxStyle.DropDownList };
    readonly ComboBox _from = new() { Width = 200, DropDownStyle = ComboBoxStyle.DropDownList };
    readonly Button _start, _cancel, _replay;
    readonly ListView _history = new()
    {
        Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true, HideSelection = false, MultiSelect = false,
        HeaderStyle = ColumnHeaderStyle.Nonclickable, BorderStyle = BorderStyle.FixedSingle,
    };
    readonly System.Windows.Forms.Timer _tick = new() { Interval = 2000 };
    bool _filling;

    /// <summary>Shown in the window's status line (errors, what was done).</summary>
    public Action<string> Report;

    public SkyEventsPanel(SkyEventService sky)
    {
        _sky = sky;
        Dock = DockStyle.Fill;
        BackColor = Color.White;

        foreach (var (box, list) in Boxes()) { foreach (var (l, _) in list) box.Items.Add(l); box.SelectedIndex = 0; }

        Button B(string text, bool primary = false)
        {
            var b = new Button { Text = text, AutoSize = true, Height = 32, MinimumSize = new Size(110, 32), FlatStyle = FlatStyle.Flat, Margin = new Padding(0, 0, 8, 0) };
            if (primary) { b.BackColor = Accent; b.ForeColor = Color.White; b.FlatAppearance.BorderSize = 0; }
            else { b.BackColor = Color.White; b.FlatAppearance.BorderColor = Color.FromArgb(200, 200, 200); }
            return b;
        }
        _start = B("Start a showcase", primary: true);
        _cancel = B("Cancel the event");
        _replay = B("Replay the selected");

        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 9, Padding = new Padding(0, 0, 0, 0) };
        // a switch with a grey line under it saying what it does
        Control Switch(CheckBox box, string hint)
        {
            var p = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, Margin = new Padding(0, 2, 0, 4) };
            box.Margin = new Padding(0);
            p.Controls.Add(box);
            p.Controls.Add(new Label { Text = hint, AutoSize = true, ForeColor = Color.DimGray, Margin = new Padding(18, 0, 0, 0) });
            return p;
        }
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));            // status
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));            // natural
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));            // the gap between natural events
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));            // skip
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 34));        // showcase title
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 136));       // showcase choices (two columns, four rows of 32)
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));            // buttons
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 34));        // history title
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));        // history

        Label Title(string t) => new() { Text = t, Dock = DockStyle.Fill, TextAlign = ContentAlignment.BottomLeft, Font = new Font("Segoe UI", 10f, FontStyle.Bold) };
        Label Small(string t) => new() { Text = t, AutoSize = true, Margin = new Padding(0, 8, 6, 0) };

        layout.Controls.Add(_status, 0, 0);
        _natural.Margin = new Padding(0, 2, 0, 0);
        layout.Controls.Add(_natural, 0, 1);
        // the gap: two hour boxes under the switch, then one grey line for both
        var gap = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, Margin = new Padding(18, 0, 0, 4) };
        var gapRow = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0) };
        gapRow.Controls.AddRange([Small("Every"), _gapMin, Small("to"), _gapMax, Small("hours of desktop time")]);
        gap.Controls.Add(gapRow);
        gap.Controls.Add(new Label { Text = "Rare events by themselves, each wait drawn at random in that range; the same number in both makes every wait that long. Off: a running one still finishes.", AutoSize = true, MaximumSize = new Size(600, 0), ForeColor = Color.DimGray, Margin = new Padding(0) });
        layout.Controls.Add(gap, 0, 2);
        layout.Controls.Add(Switch(_skip, "It starts just before the star appears, without the two minutes of glitches first."), 0, 3);
        layout.Controls.Add(Title("Showcase"), 0, 4);
        // two columns of label and box: seed, star, path, jets | flare, afterglow, blast
        var choices = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 4, RowCount = 4, Margin = new Padding(0, 2, 0, 4) };
        choices.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 50));
        choices.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 250));
        choices.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 80));
        choices.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        for (int i = 0; i < 4; i++) choices.RowStyles.Add(new RowStyle(SizeType.Absolute, 32));
        void Row(int col, int row, string label, Control box) { choices.Controls.Add(Small(label), col, row); choices.Controls.Add(box, col + 1, row); box.Margin = new Padding(0, 4, 0, 0); }
        Row(0, 0, "Seed", _seed); Row(0, 1, "Star", _kind); Row(0, 2, "Path", _from); Row(0, 3, "Jets", _jets);
        Row(2, 0, "Flare", _flare); Row(2, 1, "Afterglow", _afterglow); Row(2, 2, "Blast", _blast);
        _jets.Width = _kind.Width = _from.Width = 230; _flare.Width = _afterglow.Width = _blast.Width = 200;
        layout.Controls.Add(choices, 0, 5);
        var buttons = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, WrapContents = false, Margin = new Padding(0, 2, 0, 0) };
        buttons.Controls.AddRange([_start, _cancel]);
        layout.Controls.Add(buttons, 0, 6);
        layout.Controls.Add(Title("Recent events"), 0, 7);
        var histBox = new Panel { Dock = DockStyle.Fill };
        var histButtons = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 42, Padding = new Padding(0, 6, 0, 0) };
        histButtons.Controls.Add(_replay);
        histBox.Controls.Add(_history);
        histBox.Controls.Add(histButtons);
        layout.Controls.Add(histBox, 0, 8);
        Controls.Add(layout);

        _history.Columns.Add("Started", 130);
        _history.Columns.Add("Seed", 100);
        _history.Columns.Add("", 90);
        _history.Columns.Add("Ended", 120);
        _history.Columns.Add("What it was", 400);

        _natural.CheckedChanged += (_, _) => { if (!_filling) _sky.SetNatural(_natural.Checked); };
        _skip.CheckedChanged += (_, _) => { if (!_filling) _sky.SetShowcaseSkipsLeadIn(_skip.Checked); };
        // the minimum never above the maximum: moving one past the other takes it along
        _gapMin.ValueChanged += (_, _) => { if (_filling) return; if (_gapMax.Value < _gapMin.Value) _gapMax.Value = _gapMin.Value; _gapApply.Stop(); _gapApply.Start(); };
        _gapMax.ValueChanged += (_, _) => { if (_filling) return; if (_gapMin.Value > _gapMax.Value) _gapMin.Value = _gapMax.Value; _gapApply.Stop(); _gapApply.Start(); };
        _gapApply.Tick += (_, _) => { _gapApply.Stop(); ApplyGap(); };
        _start.Click += (_, _) => Start(ParseSeed(), new SkyEventOptions(Jets: JetChoices[_jets.SelectedIndex].Value, Star: StarChoices[_kind.SelectedIndex].Value,
            Flare: FlareChoices[_flare.SelectedIndex].Value, Afterglow: AfterglowChoices[_afterglow.SelectedIndex].Value, Blast: BlastChoices[_blast.SelectedIndex].Value, From: FromChoices[_from.SelectedIndex].Value));
        _cancel.Click += (_, _) => { if (_sky.Cancel(" from the settings window")) Report?.Invoke("Cancelled: the sky fades back to normal."); };
        _replay.Click += (_, _) => { if (_history.SelectedItems.Count > 0 && _history.SelectedItems[0].Tag is (int seed, SkyEventOptions o)) Start(seed, o ?? new SkyEventOptions()); };
        _history.DoubleClick += (_, _) => { if (_history.SelectedItems.Count > 0 && _history.SelectedItems[0].Tag is (int seed, SkyEventOptions o)) Fill(seed, o); };
        _history.SelectedIndexChanged += (_, _) => _replay.Enabled = _history.SelectedItems.Count > 0;
        _seed.KeyDown += (_, e) => { if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; _start.PerformClick(); } };

        _sky.Changed += Refill;
        _tick.Tick += (_, _) => { if (Visible) _status.Text = _sky.StatusText(); };
        VisibleChanged += (_, _) => { if (Visible) { Refill(); _tick.Start(); } else _tick.Stop(); };
        Refill();
    }

    static NumericUpDown GapBox() => new()
    {
        Width = 64, DecimalPlaces = 1, Increment = (decimal)SkyEventEngine.GapStepHours,
        Minimum = (decimal)SkyEventEngine.LeastGapHours, Maximum = (decimal)SkyEventEngine.MostGapHours, Margin = new Padding(0, 4, 6, 0),
    };

    void ApplyGap()
    {
        if (IsDisposed) return;
        try
        {
            _sky.SetGap((double)_gapMin.Value, (double)_gapMax.Value, " from the settings window");
            Report?.Invoke($"Natural events every {_sky.GapText()} of desktop time.");
        }
        catch (ArgumentOutOfRangeException ex) { Report?.Invoke(ex.Message); }
        _filling = true;   // show the range as kept (rounded to half hours)
        _gapMin.Value = (decimal)_sky.GapMinHours; _gapMax.Value = (decimal)_sky.GapMaxHours;
        _filling = false;
    }

    /// <summary>The seed box: empty for a new seed; -1 if it holds something that is not a seed.</summary>
    int? ParseSeed()
    {
        var t = _seed.Text.Trim();
        if (t.Length == 0) return null;
        return int.TryParse(t, NumberStyles.Integer, CultureInfo.InvariantCulture, out var s) && s > 0 ? s : -1;
    }

    /// <summary>The boxes and their choices, in one place.</summary>
    IEnumerable<(ComboBox, (string Label, string Value)[])> Boxes() =>
        [(_jets, JetChoices), (_kind, StarChoices), (_flare, FlareChoices), (_afterglow, AfterglowChoices), (_blast, BlastChoices), (_from, FromChoices)];

    /// <summary>Puts an event's seed and choices into the boxes (a double-click in the list), to change one and start it.</summary>
    void Fill(int seed, SkyEventOptions o)
    {
        _seed.Text = seed.ToString(CultureInfo.InvariantCulture);
        static int At((string, string Value)[] c, string v) => Math.Max(0, Array.FindIndex(c, x => x.Value == v));
        _jets.SelectedIndex = At(JetChoices, o?.Jets); _kind.SelectedIndex = At(StarChoices, o?.Star ?? (o?.Kind == "giant" ? "giant" : null));
        _flare.SelectedIndex = At(FlareChoices, o?.Flare ?? (o?.Kind == "partial" ? "faint" : o?.Kind == "full" ? "bright" : null));
        _afterglow.SelectedIndex = At(AfterglowChoices, o?.Afterglow); _blast.SelectedIndex = At(BlastChoices, o?.Blast);
        _from.SelectedIndex = At(FromChoices, o?.From);
    }

    void Start(int? seed, SkyEventOptions options)
    {
        if (seed == -1) { Report?.Invoke("A seed is a whole number from 1 to 2000000000 (or leave it empty for a new one)."); _seed.Focus(); return; }
        try
        {
            var ev = _sky.StartShowcase(seed, options, from: " from the settings window");
            Report?.Invoke(FormattableString.Invariant($"Showcase started: seed {ev.Seed}. Look out of the window{(ev.Tau > 0 ? "" : " (two minutes of lead-in first)")}."));
        }
        catch (ArgumentException ex) { Report?.Invoke(ex.Message); }
    }

    void Refill()
    {
        if (IsDisposed) return;
        _filling = true;
        var st = _sky.State;
        _status.Text = _sky.StatusText();
        _natural.Checked = !st.NaturalOff;
        _skip.Checked = st.ShowcaseSkipsLeadIn;
        if (!_gapApply.Enabled && !_gapMin.Focused && !_gapMax.Focused)   // not while the user is changing them
        {
            _gapMin.Value = (decimal)_sky.GapMinHours;
            _gapMax.Value = (decimal)_sky.GapMaxHours;
        }
        _cancel.Enabled = _sky.Current != null;
        _history.BeginUpdate();
        _history.Items.Clear();
        var rows = st.History.Reverse().Select(h => (h.Id, h.Seed, h.Showcase, h.StartedUtc, Ending: h.Ending, h.Summary, h.Options)).ToList();
        if (_sky.Current is { } c) rows.Insert(0, (c.Id, c.Seed, c.Showcase, c.StartedUtc, "running now", c.Summary, c.Options is { Any: true } ? c.Options : null));
        foreach (var r in rows)
            _history.Items.Add(new ListViewItem([r.StartedUtc.ToLocalTime().ToString("d.M. HH:mm", CultureInfo.InvariantCulture), r.Seed.ToString(CultureInfo.InvariantCulture),
                r.Showcase ? "showcase" : "natural", r.Ending, r.Summary ?? ""]) { Tag = (r.Seed, r.Options) });
        _history.EndUpdate();
        _replay.Enabled = _history.SelectedItems.Count > 0;
        _filling = false;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            if (_gapApply.Enabled) { _gapApply.Stop(); try { _sky.SetGap((double)_gapMin.Value, (double)_gapMax.Value, " from the settings window"); } catch (ArgumentOutOfRangeException) { } }
            _sky.Changed -= Refill; _tick.Dispose(); _gapApply.Dispose();
        }
        base.Dispose(disposing);
    }
}
