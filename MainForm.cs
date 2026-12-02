using System.Diagnostics;

namespace AioLite;

// settings window, cree quand on l'ouvre et detruite quand on la ferme
// a gauche la liste des videos, a droite l'apercu de l'ecran + les reglages
sealed class MainForm : Form
{
    static readonly string[] VideoExts = [".mp4", ".mkv", ".mov", ".avi", ".webm", ".wmv", ".m4v", ".gif", ".jpg", ".jpeg", ".png", ".webp", ".bmp"];

    readonly App _app;
    readonly Panel _side = new();
    readonly SearchBox _search = new();
    readonly PlainButton _add = new() { Text = L.T("&Ajouter", "&Add") };
    readonly VideoList _list = new() { AllowDrop = true };
    readonly PlainButton _options = new() { Text = "&Options" };
    readonly Label _usage = Lbl("", Theme.Small, true);
    readonly Preview _preview = new();
    readonly Label _name = Lbl("", Theme.Name), _status = Lbl("", Theme.Body, true);
    readonly PlainButton _pause = new() { Text = "Pause" };
    readonly Label _lBright = Lbl("", Theme.Small, true), _lFit = Lbl(L.T("Cadrage", "Framing"), Theme.Small, true), _lFps = Lbl(L.T("Images/s max", "Max fps"), Theme.Small, true);
    readonly Slider _bright = new() { AccessibleName = L.T("Luminosité", "Brightness") };
    readonly Segments _fit = new() { Items = [L.T("Ajuster", "Fit"), L.T("Remplir", "Fill")], AccessibleName = L.T("Cadrage", "Framing") };
    readonly Segments _fps = new() { Items = ["30", "60"], AccessibleName = L.T("Images par seconde max", "Max frames per second") };
    readonly System.Windows.Forms.Timer _usageTimer = new() { Interval = 1000 };
    TimeSpan _lastCpu; long _lastTick;
    bool _closed;

    static Label Lbl(string t, Font f, bool dim = false) => new()
    {
        Text = t, Font = f, ForeColor = dim ? Theme.Dim : Theme.Text, AutoSize = false, AutoEllipsis = true,
        TextAlign = ContentAlignment.MiddleLeft, UseMnemonic = false,
    };
    int S(int v) => LogicalToDeviceUnits(v);

    public MainForm(App app)
    {
        _app = app;
        Text = "AIO Lite";
        Icon = App.AppIcon;
        ForeColor = Theme.Text;
        Font = Theme.Body;
        StartPosition = FormStartPosition.CenterScreen;
        AutoScaleMode = AutoScaleMode.None; // on scale nous meme avec S()
        ClientSize = new Size(S(1120), S(620));
        MinimumSize = new Size(S(860), S(500));
        DoubleBuffered = true;
        ResizeRedraw = true;
        AllowDrop = true;

        _side.Controls.AddRange([_search, _add, _list, _options, _usage]);
        Controls.AddRange([_side, _preview, _name, _status, _pause, _lBright, _bright, _lFit, _fit, _lFps, _fps]);
        _usage.TextAlign = ContentAlignment.MiddleRight;
        _options.Quiet = true;

        _bright.Value = app.Settings.Brightness;
        ShowBrightness();
        _bright.ValueChanged += ShowBrightness;
        _bright.Committed += () => _app.SetBrightness(_bright.Value);
        _fit.Selected = app.Settings.Fill ? 1 : 0;
        _fit.Picked += () => _app.SetFill(_fit.Selected == 1);
        _fps.Selected = app.Settings.MaxFps >= 60 ? 1 : 0;
        _fps.Picked += () => _app.SetMaxFps(_fps.Selected == 1 ? 60 : 30);
        _pause.Click += (_, _) => _app.TogglePause();
        _add.Click += (_, _) => AddViaDialog();
        _options.Click += (_, _) => ShowOptions();
        _search.Box.TextChanged += (_, _) => BuildLibrary();

        _list.MouseClick += (_, e) => { if (e.Button == MouseButtons.Left && _list.ItemAt(e.Location) >= 0) Play(_list.Picked); };
        _list.MouseUp += (_, e) =>
        {
            int i = _list.ItemAt(e.Location);
            if (e.Button != MouseButtons.Right || i < 0) return;
            _list.SelectedIndex = i;
            ShowItemMenu((LibraryItem)_list.Items[i], e.Location);
        };
        _list.KeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.Delete) Remove(_list.Picked);
            else if (e.KeyCode == Keys.Enter) Play(_list.Picked);
        };

        foreach (var c in new Control[] { this, _list })
        {
            c.DragEnter += (_, e) => e.Effect = e.Data?.GetDataPresent(DataFormats.FileDrop) == true ? DragDropEffects.Copy : DragDropEffects.None;
            c.DragDrop += (_, e) => { if (e.Data?.GetData(DataFormats.FileDrop) is string[] files) AddFiles(files); };
        }

        _app.StateChanged += RefreshState;
        _usageTimer.Tick += (_, _) => UpdateUsage();
        _usageTimer.Start();

        BuildLibrary();
        UpdateUsage();
        RefreshState();
        ApplyColors();
    }

    void ShowBrightness() => _lBright.Text = L.T("Luminosité", "Brightness") + $"  {_bright.Value} %";

    // le fond prend un tout petit peu la couleur de la video
    void ApplyColors()
    {
        BackColor = Theme.Back;
        _side.BackColor = _list.BackColor = Theme.Side;
        _search.Recolor();
        if (IsHandleCreated) Theme.TitleBar(Handle);
        Invalidate(true);
    }

    protected override void OnHandleCreated(EventArgs e) { base.OnHandleCreated(e); Theme.TitleBar(Handle); }
    protected override void OnLoad(EventArgs e) { base.OnLoad(e); DoLayout(); ActiveControl = _list; }
    protected override void OnResize(EventArgs e) { base.OnResize(e); DoLayout(); }

    protected override bool ProcessCmdKey(ref Message msg, Keys key)
    {
        if (key == (Keys.Control | Keys.F)) { _search.Box.Focus(); return true; }
        if (key == Keys.Escape && _search.Box.Focused) { _search.Box.Text = ""; _list.Focus(); return true; }
        return base.ProcessCmdKey(ref msg, key);
    }

    void DoLayout()
    {
        int W = ClientSize.Width, H = ClientSize.Height;
        if (W == 0 || H == 0) return;

        // liste
        int sw = S(288), p = S(16), foot = S(48);
        _side.SetBounds(0, 0, sw, H);
        _add.SetBounds(sw - p - S(76), p, S(76), S(32));
        _search.SetBounds(p, p, _add.Left - S(8) - p, S(32));
        _list.SetBounds(0, S(64), sw, H - S(64) - foot);
        _options.SetBounds(S(8), H - foot + S(8), S(84), S(32));
        _usage.SetBounds(sw - p - S(170), H - foot + S(8), S(170), S(32));

        // apercu 20:9 comme l'ecran, le plus grand possible
        int m = S(32), x = sw + m;
        int under = S(18) + S(54) + S(22) + S(60) + m;
        int pw = Math.Min(W - x - m, Math.Max(S(200), (H - m - under) * 20 / 9));
        int ph = pw * 9 / 20;
        int blockW = Math.Max(pw, Math.Min(W - x - m, S(500)));
        // au milieu si il reste de la place
        x += (W - x - m - blockW) / 2;
        int y = m + Math.Max(0, H - m - under - ph) / 2;
        _preview.SetBounds(x, y, pw, ph);

        // nom + statut, pause a droite
        y += ph + S(18);
        int right = x + blockW;
        _pause.SetBounds(right - S(112), y + S(9), S(112), S(36));
        _name.SetBounds(x - S(5), y, _pause.Left - x - S(12), S(32));
        _status.SetBounds(x - S(3), y + S(32), _pause.Left - x - S(12), S(22));

        // les 3 reglages sur une bande
        y += S(54) + S(22);
        int gap = S(28), fitW = S(168), fpsW = S(112);
        int bw = blockW - fitW - fpsW - 2 * gap;
        _lBright.SetBounds(x - S(3), y, bw, S(20));
        _bright.SetBounds(x - S(1), y + S(26), bw, S(32));
        _lFit.SetBounds(x + bw + gap - S(3), y, fitW, S(20));
        _fit.SetBounds(x + bw + gap, y + S(26), fitW, S(32));
        _lFps.SetBounds(right - fpsW - S(3), y, fpsW + S(3), S(20));
        _fps.SetBounds(right - fpsW, y + S(26), fpsW, S(32));
    }

    void BuildLibrary()
    {
        var find = _search.Box.Text.Trim();
        _list.BeginUpdate();
        _list.Items.Clear();
        foreach (var item in _app.Settings.Library)
        {
            if (find != "" && !item.Name.Contains(find, StringComparison.OrdinalIgnoreCase)) continue;
            _list.Items.Add(item);
            if (PathEq(item.Path, _app.Settings.Current)) _list.SelectedItem = item;
            if (!_list.HasThumb(item)) _ = LoadThumbAsync(item);
        }
        _list.EndUpdate();
        int n = _app.Settings.Library.Count;
        _search.Box.PlaceholderText = L.T($"Rechercher ({n})", $"Search ({n})");
        _list.EmptyText = find != "" ? L.T("Aucun résultat", "No results") : L.T("Glisse des vidéos ici", "Drop videos here");
        _list.Invalidate();
    }

    async Task LoadThumbAsync(LibraryItem item)
    {
        if (item.Thumb == null || !File.Exists(item.Thumb))
        {
            item.Thumb = await Task.Run(() => Encoder.ThumbnailAsync(item.Path));
            if (item.Thumb != null) _app.Settings.Save();
        }
        if (item.Thumb == null || _closed) return;
        try
        {
            var bytes = await File.ReadAllBytesAsync(item.Thumb);
            if (_closed) return;
            _list.SetThumb(item, Image.FromStream(new MemoryStream(bytes)));
            if (PathEq(item.Path, _app.Settings.Current)) RefreshState();
        }
        catch { }
    }

    void ShowItemMenu(LibraryItem item, Point p)
    {
        var menu = new ContextMenuStrip { Renderer = new MenuLook(), Font = Theme.Body, ShowImageMargin = false };
        menu.Items.Add(L.T("Afficher", "Play"), null, (_, _) => Play(item));
        menu.Items.Add(L.T("Ouvrir l'emplacement", "Open file location"), null, (_, _) =>
            Process.Start("explorer.exe", $"/select,\"{item.Path}\""));
        menu.Items.Add(L.T("Retirer de la liste", "Remove from list"), null, (_, _) => Remove(item));
        menu.Closed += (_, _) => BeginInvoke(menu.Dispose);
        menu.Show(_list, p);
    }

    // ce qu'on change presque jamais
    void ShowOptions()
    {
        var menu = new ContextMenuStrip { Renderer = new MenuLook(), Font = Theme.Body };
        menu.Items.Add(new ToolStripMenuItem(L.T("Lancer avec Windows", "Start with Windows"), null, (_, _) =>
        {
            bool on = !AutoStart.Enabled;
            AutoStart.Enabled = on;
            _app.Settings.WantAutoStart = on;
            _app.Settings.Save();
        }) { Checked = AutoStart.Enabled });
        menu.Items.Add(new ToolStripSeparator());
        // BeginInvoke parce que la fenetre se ferme pendant le click sinon
        menu.Items.Add(new ToolStripMenuItem("Français", null, (_, _) => BeginInvoke(() => _app.SetLanguage("fr"))) { Checked = !L.En });
        menu.Items.Add(new ToolStripMenuItem("English", null, (_, _) => BeginInvoke(() => _app.SetLanguage("en"))) { Checked = L.En });
        menu.Items.Add(new ToolStripSeparator());
        var i = _app.Player.Info;
        menu.Items.Add(new ToolStripMenuItem(i == null ? L.T("Aucun écran connecté", "No screen connected")
            : L.T("Écran ", "Screen ") + $"{i.Width} × {i.Height}, firmware {i.Version}") { Enabled = false });
        menu.Closed += (_, _) => { if (IsHandleCreated) BeginInvoke(menu.Dispose); };
        menu.Show(_options, new Point(0, 0), ToolStripDropDownDirection.AboveRight);
    }

    void Play(LibraryItem? item)
    {
        if (item == null || PathEq(item.Path, _app.Settings.Current)) return; // deja affichee
        _app.SelectVideo(item.Path);
        RefreshState();
    }

    // retire juste de la liste, le fichier est pas supprime
    void Remove(LibraryItem? item)
    {
        if (item == null) return;
        _app.Settings.Library.Remove(item);
        _app.Settings.Save();
        BuildLibrary();
    }

    void AddViaDialog()
    {
        using var dlg = new OpenFileDialog
        {
            Title = L.T("Ajouter des vidéos", "Add videos"),
            Multiselect = true,
            Filter = L.T("Vidéos et images|", "Videos and images|") + string.Join(";", VideoExts.Select(x => "*" + x))
                     + L.T("|Tous les fichiers|*.*", "|All files|*.*"),
        };
        if (dlg.ShowDialog(this) == DialogResult.OK) AddFiles(dlg.FileNames);
    }

    void AddFiles(IEnumerable<string> files)
    {
        LibraryItem? last = null;
        foreach (var f in files)
        {
            if (!VideoExts.Contains(Path.GetExtension(f).ToLowerInvariant())) continue;
            var existing = _app.Settings.Library.FirstOrDefault(l => PathEq(l.Path, f));
            if (existing != null) { last = existing; continue; }
            last = new LibraryItem { Name = Path.GetFileNameWithoutExtension(f), Path = f };
            _app.Settings.Library.Add(last);
        }
        _app.Settings.Save();
        if (last != null) _app.SelectVideo(last.Path);
        _search.Box.Text = "";
        BuildLibrary();
        RefreshState();
    }

    void RefreshState()
    {
        if (_closed || IsDisposed) return;
        var p = _app.Player;
        var cur = _app.Settings.Current;
        bool preparing = _app.PrepareProgress >= 0;
        _list.Current = cur;
        _name.Text = _app.Settings.Library.FirstOrDefault(l => PathEq(l.Path, cur))?.Name ?? Path.GetFileNameWithoutExtension(cur) ?? "";
        _status.Text = preparing ? L.T($"Préparation de la vidéo, {_app.PrepareProgress * 100:0} %", $"Preparing the video, {_app.PrepareProgress * 100:0} %")
            : p.State == PlayerState.Playing ? L.T("Lecture, ", "Playing, ") + $"{(p.Fps > 0 ? p.Fps : p.SourceFps):0} {L.T("images/s", "fps")}"
            : p.StatusText;
        _pause.Text = _app.Settings.Paused ? L.T("Reprendre", "Resume") : "Pause";

        var thumb = _list.Thumb(cur);
        if (thumb != null && Theme.TakeAccent(thumb)) ApplyColors();
        _preview.Poster = thumb;
        _preview.Progress = preparing ? _app.PrepareProgress : -1;
        if (p.Info != null) _preview.Angle = p.Info.Angle;
        _preview.Show(preparing || !PathEq(p.ClipSource, cur) ? null : p.Clip, !_app.Settings.Paused);
        _preview.Invalidate();
    }

    void UpdateUsage()
    {
        using var proc = Process.GetCurrentProcess();
        var cpu = proc.TotalProcessorTime;
        long now = Environment.TickCount64;
        string cpuTxt = "";
        if (_lastTick != 0)
        {
            double pct = (cpu - _lastCpu).TotalMilliseconds / Math.Max(1, now - _lastTick) / Environment.ProcessorCount * 100;
            cpuTxt = $"CPU {pct:0.0} %    ";
        }
        _lastCpu = cpu; _lastTick = now;
        _usage.Text = $"{cpuTxt}RAM {proc.PrivateMemorySize64 / 1048576.0:0} {L.T("Mo", "MB")}";
    }

    static bool PathEq(string? a, string? b) => a != null && b != null && string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        _closed = true;
        _app.StateChanged -= RefreshState;
        _usageTimer.Dispose();
        base.OnFormClosed(e);
    }
}
