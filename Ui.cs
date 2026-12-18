using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;

namespace AioLite;

// couleurs: des gris, plus une couleur prise dans la video en cours
static class Theme
{
    static bool Dark => Application.IsDarkModeEnabled;
    static Color Rgb(int v) => Color.FromArgb(v >> 16 & 255, v >> 8 & 255, v & 255);
    static Color Pick(int dark, int light) => Rgb(Dark ? dark : light);
    static Color Mix(Color a, Color b, double k) => Color.FromArgb((int)(a.R + (b.R - a.R) * k), (int)(a.G + (b.G - a.G) * k), (int)(a.B + (b.B - a.B) * k));
    static Color Tint(int dark, int light, double k) => _accent is { } c ? Mix(Pick(dark, light), c, k) : Pick(dark, light);

    static Color? _accent;
    public static Color Accent => _accent ?? Pick(0xB4B4B4, 0x5A5A5A);

    public static Color Back => Tint(0x1C1C1C, 0xFBFBFB, .07);
    public static Color Side => Tint(0x151515, 0xF3F3F3, .06);
    public static Color Text => Pick(0xF0F0F0, 0x1B1B1B);
    public static Color Dim => Pick(0xA2A2A2, 0x5F5F5F);
    public static Color Hover => Tint(0x222222, 0xEAEAEA, .08);
    public static Color Sel => Tint(0x2C2C2C, 0xE0E0E0, .16);
    public static Color Ctl => Tint(0x2A2A2A, 0xE9E9E9, .08);
    public static Color CtlHover => Tint(0x363636, 0xDEDEDE, .10);
    public static Color Line => Tint(0x3A3A3A, 0xD4D4D4, .08);

    // la teinte la plus presente dans la vignette. true si ca a change
    public static bool TakeAccent(Image img)
    {
        var bins = new double[24];
        using (var bmp = new Bitmap(img, 40, 18))
            for (int y = 0; y < bmp.Height; y++)
            for (int x = 0; x < bmp.Width; x++)
            {
                var p = bmp.GetPixel(x, y);
                double max = Math.Max(p.R, Math.Max(p.G, p.B)), min = Math.Min(p.R, Math.Min(p.G, p.B));
                if (max == 0) continue;
                double sat = (max - min) / max;
                if (sat > .2) bins[(int)(p.GetHue() / 15) % 24] += sat * max / 255;
            }
        // on lisse avec les voisins
        int best = 0; double bestV = 0;
        for (int i = 0; i < 24; i++)
        {
            double v = bins[i] + (bins[(i + 1) % 24] + bins[(i + 23) % 24]) / 2;
            if (v > bestV) { bestV = v; best = i; }
        }
        Color? c = bestV < 12 ? null : Hsl(best * 15 + 7.5, Dark ? .55 : .50, Dark ? .64 : .42); // video grise = pas de couleur
        if (c == _accent) return false;
        _accent = c;
        return true;
    }

    static Color Hsl(double h, double s, double l)
    {
        double F(double n)
        {
            double k = (n + h / 30) % 12;
            return l - s * Math.Min(l, 1 - l) * Math.Max(-1, Math.Min(Math.Min(k - 3, 9 - k), 1));
        }
        return Color.FromArgb((int)(F(0) * 255), (int)(F(8) * 255), (int)(F(4) * 255));
    }

    static string Fam(string name, string fallback) => FontFamily.Families.Any(f => f.Name == name) ? name : fallback;
    public static readonly Font Name = new(Fam("Segoe UI Variable Display Semib", "Segoe UI Semibold"), 16f);
    public static readonly Font Body = new(Fam("Segoe UI Variable Text", "Segoe UI"), 9.75f);
    public static readonly Font Strong = new(Fam("Segoe UI Variable Text Semibold", "Segoe UI Semibold"), 9.75f);
    public static readonly Font Small = new(Fam("Segoe UI Variable Small", "Segoe UI"), 9f);

    public static GraphicsPath Round(RectangleF r, float rad)
    {
        var p = new GraphicsPath();
        float d = rad * 2;
        p.AddArc(r.X, r.Y, d, d, 180, 90);
        p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        p.CloseFigure();
        return p;
    }

    public static void FillRound(Graphics g, Color c, RectangleF r, float rad)
    {
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using var p = Round(r, rad);
        using var b = new SolidBrush(c);
        g.FillPath(b, p);
    }

    // image qui remplit le cadre, coupee au centre si il faut
    public static void Cover(Graphics g, Image img, RectangleF to)
    {
        float s = Math.Max(to.Width / img.Width, to.Height / img.Height);
        float w = to.Width / s, h = to.Height / s;
        g.DrawImage(img, to, new RectangleF((img.Width - w) / 2, (img.Height - h) / 2, w, h), GraphicsUnit.Pixel);
    }

    [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);
    public static void TitleBar(IntPtr hwnd)
    {
        int on = Dark ? 1 : 0; DwmSetWindowAttribute(hwnd, 20, ref on, 4);
        int cap = ColorTranslator.ToWin32(Side); DwmSetWindowAttribute(hwnd, 35, ref cap, 4);
    }
}

// la liste des videos a gauche. ListBox normale (clavier, molette...) mais dessinee a la main
// 2 modes: liste (1 colonne) ou grille (vignettes plus grandes, comme wallpaper engine)
sealed class VideoList : ListBox
{
    const int GridTileLogical = 240, GridGapLogical = 14, GridLabelLogical = 30, ListRowLogical = 58;
    readonly Dictionary<LibraryItem, Image> _thumbs = [];
    readonly HashSet<LibraryItem> _asked = [];
    int _hover = -1;
    bool _grid;
    string? _current;
    public string EmptyText { get; set; } = "";
    // une vignette est demandee quand elle devient visible
    public event Action<LibraryItem>? ThumbNeeded;

    public VideoList()
    {
        DrawMode = DrawMode.OwnerDrawFixed;
        BorderStyle = BorderStyle.None;
        IntegralHeight = false;
        BackColor = Theme.Side;
        ForeColor = Theme.Text;
        Font = Theme.Body;
        ItemHeight = LogicalToDeviceUnits(ListRowLogical);
        // double buffer sinon ca clignote au survol
        SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
    }

    // true = grille, false = liste
    public bool Grid
    {
        get => _grid;
        set
        {
            if (_grid == value) return;
            _grid = value;
            ItemHeight = _grid ? LogicalToDeviceUnits(GridTileLogical * 9 / 16 + GridLabelLogical + GridGapLogical) : LogicalToDeviceUnits(ListRowLogical);
            ClearThumbs();
            if (Items.Count > 0) TopIndex = 0;
        }
    }

    // taille des vignettes demandees (la grille en a de plus grandes)
    public Size ThumbSize => _grid
        ? new Size(LogicalToDeviceUnits(GridTileLogical), LogicalToDeviceUnits(GridTileLogical * 9 / 16))
        : new Size(LogicalToDeviceUnits(104), LogicalToDeviceUnits(52));

    int Cw => LogicalToDeviceUnits(GridTileLogical + GridGapLogical);
    int Cols => _grid ? Math.Max(1, (ClientSize.Width - LogicalToDeviceUnits(GridGapLogical)) / Cw) : 1;
    int Rows => Math.Max(1, ClientSize.Height / ItemHeight);
    int TotalRows => (Items.Count + Cols - 1) / Cols;
    int MaxTop => Math.Max(0, TotalRows - Rows) * Cols;

    // pas un ListBox avec sa barre de defilement windows, la notre
    protected override CreateParams CreateParams { get { var cp = base.CreateParams; cp.Style &= ~0x00200000; return cp; } }

    RectangleF Bar
    {
        get
        {
            if (MaxTop == 0) return RectangleF.Empty;
            float h = Math.Max(LogicalToDeviceUnits(30), ClientSize.Height * (float)Rows / TotalRows), w = LogicalToDeviceUnits(4);
            float travel = ClientSize.Height - h;
            return new RectangleF(ClientSize.Width - w - LogicalToDeviceUnits(4), travel * TopIndex / MaxTop, w, h);
        }
    }
    bool OnBar(Point p) => MaxTop > 0 && p.X >= ClientSize.Width - LogicalToDeviceUnits(12);

    // on defile par ligne, jamais au milieu d'une ligne de grille
    void ScrollTo(int top)
    {
        top = Math.Clamp(top, 0, MaxTop);
        top -= top % Cols;
        if (top != TopIndex) { TopIndex = top; Invalidate(); }
    }

    int _barGrab, _wheel;
    bool _barDrag;

    const int WM_LBUTTONDOWN = 0x201, WM_LBUTTONDBLCLK = 0x203, WM_KEYDOWN = 0x100;
    protected override void WndProc(ref Message m)
    {
        // clic sur la barre: ca doit pas choisir une video
        if (m.Msg is WM_LBUTTONDOWN or WM_LBUTTONDBLCLK)
        {
            var p = new Point((short)(m.LParam.ToInt64() & 0xFFFF), (short)(m.LParam.ToInt64() >> 16 & 0xFFFF));
            if (OnBar(p))
            {
                var b = Bar;
                if (p.Y < b.Top || p.Y > b.Bottom) ScrollTo(TopIndex + (p.Y < b.Top ? -Rows * Cols : Rows * Cols));
                else { _barDrag = true; _barGrab = p.Y - (int)b.Top; Capture = true; }
                return;
            }
        }
        base.WndProc(ref m);
        if (m.Msg == WM_KEYDOWN) Invalidate();
    }

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        // pas base.OnMouseWheel: sans barre windows la listbox scrolle pas toute seule
        _wheel += e.Delta;
        int n = _wheel / 120;
        _wheel -= n * 120;
        ScrollTo(TopIndex - n * Cols);
        _hover = ItemAt(PointToClient(MousePosition));
        Invalidate();
    }

    protected override void OnMouseUp(MouseEventArgs e) { if (_barDrag) { _barDrag = false; Capture = false; return; } base.OnMouseUp(e); }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        if (_barDrag)
        {
            float free = ClientSize.Height - Bar.Height;
            if (free > 0) ScrollTo((int)Math.Round((e.Y - _barGrab) / free * MaxTop));
            return;
        }
        base.OnMouseMove(e);
        int i = OnBar(e.Location) ? -1 : ItemAt(e.Location);
        if (i != _hover) { _hover = i; Invalidate(); }
    }

    protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); _hover = -1; Invalidate(); }

    // les fleches du clavier: on fait defiler jusqu'a la ligne choisie
    protected override void OnSelectedIndexChanged(EventArgs e)
    {
        base.OnSelectedIndexChanged(e);
        if (SelectedIndex >= 0 && Rows > 0)
        {
            int cols = Cols, sel = SelectedIndex / cols * cols;
            if (sel < TopIndex) ScrollTo(sel);
            else if (sel >= TopIndex + Rows * cols) ScrollTo(sel - (Rows - 1) * cols);
        }
        Invalidate();
    }

    protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
    protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }

    public string? Current { get => _current; set { _current = value; Invalidate(); } }

    public LibraryItem? Picked => SelectedItem as LibraryItem;

    public int ItemAt(Point p)
    {
        if (OnBar(p) || p.X < 0 || p.Y < 0) return -1;
        int cols = Cols;
        int col = _grid ? p.X / Cw : 0;
        if (col >= cols) return -1;
        int i = TopIndex + (p.Y / ItemHeight) * cols + col;
        return i < Items.Count ? i : -1;
    }

    public void SetThumb(LibraryItem item, Image img)
    {
        if (_thumbs.Remove(item, out var old)) old.Dispose();
        _thumbs[item] = img;
        Trim();
        Invalidate();
    }

    public bool HasThumb(LibraryItem item) => _thumbs.ContainsKey(item);

    public Image? Thumb(string? path) => _thumbs.FirstOrDefault(t => string.Equals(t.Key.Path, path, StringComparison.OrdinalIgnoreCase)).Value;

    // on garde max 60 vignettes en memoire, on vire celles qui ne sont pas a l'ecran
    void Trim()
    {
        const int keep = 60;
        if (_thumbs.Count <= keep) return;
        int top = TopIndex, bottom = top + Rows * Cols + Cols;
        var visible = new HashSet<LibraryItem>(Items.Cast<LibraryItem>().Skip(top).Take(bottom - top));
        foreach (var k in _thumbs.Keys.Where(k => !visible.Contains(k)).ToList())
        {
            if (_thumbs.Count <= keep) break;
            _thumbs[k].Dispose();
            _thumbs.Remove(k);
            _asked.Remove(k);
        }
    }

    // on vide tout (changement de source, de mode, fermeture)
    public void ClearThumbs()
    {
        foreach (var t in _thumbs.Values) t.Dispose();
        _thumbs.Clear();
        _asked.Clear();
        Invalidate();
    }

    // la liste a change: on redemande les vignettes visibles
    public void ResetRequests() => _asked.Clear();

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(BackColor);
        if (Items.Count == 0)
        {
            TextRenderer.DrawText(g, EmptyText, Theme.Body, new Rectangle(0, 0, ClientSize.Width, LogicalToDeviceUnits(80)), Theme.Dim, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
            return;
        }
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        int cols = Cols, last = Math.Min(Items.Count, TopIndex + Rows * cols + cols);
        for (int i = TopIndex; i < last; i++)
        {
            var item = (LibraryItem)Items[i];
            if (!_thumbs.ContainsKey(item) && _asked.Add(item)) ThumbNeeded?.Invoke(item);
            var cell = CellRect(i - TopIndex, cols);
            if (cell.Top >= ClientSize.Height) break;
            DrawItem(g, item, i, cell);
        }
        var bar = Bar;
        if (!bar.IsEmpty) Theme.FillRound(g, Theme.Line, bar, bar.Width / 2);
    }

    Rectangle CellRect(int k, int cols)
    {
        int row = k / cols, col = k % cols;
        if (!_grid) return new Rectangle(0, row * ItemHeight, ClientSize.Width, ItemHeight);
        int pad = LogicalToDeviceUnits(GridGapLogical) / 2;
        return new Rectangle(pad + col * Cw, row * ItemHeight + pad, ThumbSize.Width, ItemHeight - 2 * pad);
    }

    void DrawItem(Graphics g, LibraryItem item, int i, Rectangle r)
    {
        bool playing = string.Equals(item.Path, _current, StringComparison.OrdinalIgnoreCase);
        // fichier supprime ou deplace: on le dit au lieu d'afficher rien
        bool missing = !File.Exists(item.Path);
        string label = missing ? item.Name + L.T("  (introuvable)", "  (missing)") : item.Name;
        Color? bg = playing ? Theme.Sel : i == _hover ? Theme.Hover : null;
        Rectangle img, txt;

        if (_grid)
        {
            // grille: vignette en haut, nom dessous
            if (bg is { } gc) Theme.FillRound(g, gc, r, LogicalToDeviceUnits(6));
            img = new Rectangle(r.X, r.Y, r.Width, r.Height - LogicalToDeviceUnits(GridLabelLogical));
            txt = new Rectangle(r.X + LogicalToDeviceUnits(6), img.Bottom + LogicalToDeviceUnits(2), r.Width - LogicalToDeviceUnits(12), LogicalToDeviceUnits(GridLabelLogical - 2));
        }
        else
        {
            // liste: petite vignette a gauche, nom a droite
            if (bg is { } lc) { using var b = new SolidBrush(lc); g.FillRectangle(b, r); }
            int pad = LogicalToDeviceUnits(16), th = LogicalToDeviceUnits(42), tw = th * 20 / 9;
            img = new Rectangle(r.X + pad, r.Y + (r.Height - th) / 2, tw, th);
            txt = Rectangle.FromLTRB(img.Right + LogicalToDeviceUnits(12), r.Top, r.Right - LogicalToDeviceUnits(8), r.Bottom);
        }

        if (_thumbs.TryGetValue(item, out var t)) Theme.Cover(g, t, img);
        else { using var b = new SolidBrush(Theme.Ctl); g.FillRectangle(b, img); }
        if (playing)
        {
            // petit triangle de lecture sur la vignette
            using var veil = new SolidBrush(Color.FromArgb(120, 0, 0, 0));
            g.FillRectangle(veil, img);
            float s = LogicalToDeviceUnits(6), cx = img.X + img.Width / 2f - s * .7f, cy = img.Y + img.Height / 2f;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.FillPolygon(Brushes.White, [new PointF(cx, cy - s), new PointF(cx + s * 1.7f, cy), new PointF(cx, cy + s)]);
            g.SmoothingMode = SmoothingMode.None;
        }

        TextRenderer.DrawText(g, label, playing && !missing ? Theme.Strong : Theme.Body, txt, playing && !missing ? Theme.Text : Theme.Dim,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
        // choisie au clavier
        if (i == SelectedIndex && Focused && ShowFocusCues) ControlPaint.DrawFocusRectangle(g, Rectangle.Inflate(r, -2, -2));
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) { foreach (var t in _thumbs.Values) t.Dispose(); _thumbs.Clear(); }
        base.Dispose(disposing);
    }
}

// ce que l'ecran affiche. lit les images dans le fichier .aio (le meme que le player), ~12 par seconde
sealed class Preview : Control
{
    readonly System.Windows.Forms.Timer _timer = new() { Interval = 80 };
    readonly byte[] _buf = new byte[512 * 1024];
    FileStream? _fs;
    string? _file;
    int _skip;
    Bitmap? _frame, _poster;
    Image? _posterOf;

    public Image? Poster { get; set; }   // affiche en attendant
    public int Angle { get; set; } = 90;
    public double Progress { get => _progress; set { if (_progress == value) return; _progress = value; Invalidate(); } }
    double _progress = -1;

    public Preview()
    {
        SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        TabStop = false;
        _timer.Tick += (_, _) => Next();
    }

    public void Show(string? file, bool playing)
    {
        if (file != _file)
        {
            _file = file;
            _fs?.Dispose(); _fs = null;
            _frame?.Dispose(); _frame = null;
            Invalidate();
            if (file != null && File.Exists(file))
            {
                try
                {
                    _fs = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1);
                    _fs.ReadExactly(_buf, 0, 8);
                    _skip = Math.Max(0, (int)Math.Round(BitConverter.ToInt32(_buf, 4) / 1000.0 * _timer.Interval / 1000) - 1);
                    Next();
                }
                catch { _fs?.Dispose(); _fs = null; }
            }
        }
        _timer.Enabled = playing && _fs != null;
    }

    void Next()
    {
        if (_fs == null || FindForm() is not { WindowState: not FormWindowState.Minimized }) return;
        try
        {
            int len = 0;
            for (int i = 0; i <= _skip; i++)
            {
                if (_fs.Read(_buf, 0, 4) < 4) { _fs.Position = 8; if (_fs.Read(_buf, 0, 4) < 4) return; }
                len = BitConverter.ToInt32(_buf, 0);
                if (len <= 0 || len > _buf.Length) return;
                if (i < _skip) _fs.Position += len + 2;
            }
            _fs.ReadExactly(_buf, 0, len);
            _fs.Position += 2;
            using var ms = new MemoryStream(_buf, 0, len);
            using var jpg = Image.FromStream(ms, false, false);
            // l'image est tournee pour l'ecran, on la remet droite
            int w = Inner.Width, h = Inner.Height;
            if (w < 2 || h < 2) return;
            if (_frame == null || _frame.Width != w || _frame.Height != h) { _frame?.Dispose(); _frame = new Bitmap(w, h, System.Drawing.Imaging.PixelFormat.Format32bppPArgb); }
            using (var g = Graphics.FromImage(_frame))
            {
                g.InterpolationMode = InterpolationMode.Bilinear;
                g.TranslateTransform(w / 2f, h / 2f);
                g.RotateTransform(-Angle);
                bool side = Angle is 90 or 270;
                float dw = side ? h : w, dh = side ? w : h;
                g.DrawImage(jpg, -dw / 2, -dh / 2, dw, dh);
            }
            Invalidate();
        }
        catch { _timer.Stop(); }
    }

    // la dalle sans le bord noir
    Rectangle Inner { get { int b = Math.Max(3, Height / 45); return Rectangle.Inflate(ClientRectangle, -b, -b); } }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(Parent?.BackColor ?? Theme.Back);
        var r = Inner;
        if (r.Width < 8 || r.Height < 8) return;
        float rad = Height / 22f;
        Theme.FillRound(g, Color.Black, new RectangleF(0, 0, Width, Height), rad + r.X);

        Image? img = _frame;
        if (img == null && Poster != null)
        {
            if (_poster == null || _posterOf != Poster || _poster.Size != r.Size)
            {
                _poster?.Dispose();
                _poster = new Bitmap(r.Width, r.Height, System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
                _posterOf = Poster;
                using var pg = Graphics.FromImage(_poster);
                pg.InterpolationMode = InterpolationMode.HighQualityBicubic;
                Theme.Cover(pg, Poster, new RectangleF(0, 0, r.Width, r.Height));
            }
            img = _poster;
        }
        if (img != null)
        {
            // image posee telle quelle puis les coins repeints en noir (une texture arrondie bouffait 3x plus de cpu)
            g.SmoothingMode = SmoothingMode.None;
            g.CompositingMode = CompositingMode.SourceCopy;
            if (img.Size == r.Size) g.DrawImageUnscaled(img, r.Location); else g.DrawImage(img, r);
            g.CompositingMode = CompositingMode.SourceOver;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using var path = Theme.Round(r, rad);
            path.AddRectangle(RectangleF.Inflate(r, .5f, .5f)); // trou arrondi dans un rectangle
            g.FillPath(Brushes.Black, path);
        }
        // le trou a gauche comme sur le vrai ecran
        float d = Height * .042f;
        g.FillEllipse(Brushes.Black, r.X + Height * .03f, Height / 2f - d / 2, d, d);

        if (_progress >= 0)
        {
            int h = LogicalToDeviceUnits(4), pad = (int)rad + r.X;
            var bar = new RectangleF(pad, r.Bottom - h - LogicalToDeviceUnits(10), Width - 2 * pad, h);
            using var back = new SolidBrush(Color.FromArgb(170, 0, 0, 0));
            g.FillRectangle(back, RectangleF.Inflate(bar, 1, 1));
            g.FillRectangle(Brushes.White, bar.X, bar.Y, bar.Width * (float)Math.Clamp(_progress, 0, 1), bar.Height);
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) { _timer.Dispose(); _fs?.Dispose(); _frame?.Dispose(); _poster?.Dispose(); }
        base.Dispose(disposing);
    }
}

// bouton gris tout simple
class PlainButton : Button
{
    protected bool Over;
    public bool Quiet { get; set; }   // pas de fond tant qu'on est pas dessus
    public PlainButton()
    {
        SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        Font = Theme.Body;
        FlatStyle = FlatStyle.Flat; // sinon en sombre windows dessine le bouton a notre place
        FlatAppearance.BorderSize = 0;
    }
    protected override void OnMouseEnter(EventArgs e) { Over = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { Over = false; Invalidate(); base.OnMouseLeave(e); }
    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(Parent?.BackColor ?? Theme.Back);
        if (!Quiet || Over) Theme.FillRound(g, Over ? Theme.CtlHover : Theme.Ctl, new RectangleF(0, 0, Width, Height), LogicalToDeviceUnits(4));
        DrawInside(g);
        if (Focused && ShowFocusCues) ControlPaint.DrawFocusRectangle(g, Rectangle.Inflate(ClientRectangle, -3, -3));
    }
    protected virtual void DrawInside(Graphics g) =>
        TextRenderer.DrawText(g, Text, Font, ClientRectangle, Theme.Text,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | (ShowKeyboardCues ? 0 : TextFormatFlags.HidePrefix));
}

// 2 choix cote a cote
sealed class Segments : Control
{
    string[] _items = [];
    int _sel, _hover = -1;
    public event Action? Picked;
    public string[] Items { get => _items; set { _items = value; Invalidate(); } }
    public int Selected { get => _sel; set { _sel = value; AccessibleDescription = _items[value]; Invalidate(); } }

    public Segments()
    {
        SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
        TabStop = true;
        Font = Theme.Body;
    }

    void Choose(int i)
    {
        i = Math.Clamp(i, 0, _items.Length - 1);
        if (i == _sel) return;
        Selected = i;
        Picked?.Invoke();
    }
    int At(int x) => Math.Clamp(x * _items.Length / Math.Max(1, Width), 0, _items.Length - 1);
    protected override void OnMouseDown(MouseEventArgs e) { base.OnMouseDown(e); if (e.Button == MouseButtons.Left) { Focus(); Choose(At(e.X)); } }
    protected override void OnMouseMove(MouseEventArgs e) { base.OnMouseMove(e); int i = At(e.X); if (i != _hover) { _hover = i; Invalidate(); } }
    protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); _hover = -1; Invalidate(); }
    protected override bool IsInputKey(Keys k) => k is Keys.Left or Keys.Right || base.IsInputKey(k);
    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.KeyCode == Keys.Left) Choose(_sel - 1); else if (e.KeyCode == Keys.Right) Choose(_sel + 1);
    }
    protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
    protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(Parent?.BackColor ?? Theme.Back);
        float rad = LogicalToDeviceUnits(4);
        Theme.FillRound(g, Theme.Ctl, new RectangleF(0, 0, Width, Height), rad);
        for (int i = 0; i < _items.Length; i++)
        {
            var r = Rectangle.FromLTRB(Width * i / _items.Length, 0, Width * (i + 1) / _items.Length, Height);
            bool on = i == _sel;
            if (on || i == _hover) Theme.FillRound(g, on ? Theme.Text : Theme.CtlHover, r, rad);
            TextRenderer.DrawText(g, _items[i], on ? Theme.Strong : Font, r, on ? Theme.Back : Theme.Text,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
        }
        if (Focused && ShowFocusCues) ControlPaint.DrawFocusRectangle(g, Rectangle.Inflate(ClientRectangle, -2, -2));
    }
}

// champ de recherche
sealed class SearchBox : Control
{
    public TextBox Box { get; } = new() { BorderStyle = BorderStyle.None };
    public SearchBox()
    {
        SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        TabStop = false;
        Cursor = Cursors.IBeam;
        Box.Font = Theme.Body;
        Controls.Add(Box);
        Recolor();
    }
    public void Recolor() { Box.BackColor = Theme.Ctl; Box.ForeColor = Theme.Text; Invalidate(); }
    protected override void OnClick(EventArgs e) { base.OnClick(e); Box.Focus(); }
    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        int p = LogicalToDeviceUnits(32);
        Box.SetBounds(p, (Height - Box.Height) / 2, Width - p - LogicalToDeviceUnits(8), Box.Height);
    }
    protected override void OnPaint(PaintEventArgs e)
    {
        e.Graphics.Clear(Parent?.BackColor ?? Theme.Side);
        Theme.FillRound(e.Graphics, Theme.Ctl, new RectangleF(0, 0, Width, Height), LogicalToDeviceUnits(4));
        // loupe
        float s = LogicalToDeviceUnits(9), x = LogicalToDeviceUnits(11), y = Height / 2f - s * .62f;
        using var pen = new Pen(Theme.Dim, LogicalToDeviceUnits(14) / 10f);
        e.Graphics.DrawEllipse(pen, x, y, s, s);
        e.Graphics.DrawLine(pen, x + s * .86f, y + s * .86f, x + s * 1.32f, y + s * 1.32f);
    }
}

sealed class Slider : Control
{
    int _value = 50;
    bool _drag;
    public int Min { get; set; } = 5;
    public int Max { get; set; } = 100;
    public event Action? ValueChanged;   // while dragging
    public event Action? Committed;      // quand on lache
    public int Value { get => _value; set { int v = Math.Clamp(value, Min, Max); if (v == _value) return; _value = v; Invalidate(); ValueChanged?.Invoke(); } }

    public Slider()
    {
        SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
        TabStop = true;
        AccessibleRole = AccessibleRole.Slider;
    }

    int R => LogicalToDeviceUnits(7);
    void FromX(int x) => Value = Min + (int)Math.Round((x - R) / (double)Math.Max(1, Width - 2 * R) * (Max - Min));
    protected override void OnMouseDown(MouseEventArgs e) { base.OnMouseDown(e); if (e.Button != MouseButtons.Left) return; Focus(); _drag = true; FromX(e.X); }
    protected override void OnMouseMove(MouseEventArgs e) { base.OnMouseMove(e); if (_drag) FromX(e.X); }
    protected override void OnMouseUp(MouseEventArgs e) { base.OnMouseUp(e); if (!_drag) return; _drag = false; Committed?.Invoke(); }
    protected override bool IsInputKey(Keys k) => k is Keys.Left or Keys.Right || base.IsInputKey(k);
    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.KeyCode == Keys.Left) Value--; else if (e.KeyCode == Keys.Right) Value++;
    }
    protected override void OnKeyUp(KeyEventArgs e) { base.OnKeyUp(e); if (e.KeyCode is Keys.Left or Keys.Right) Committed?.Invoke(); }
    protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
    protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(Parent?.BackColor ?? Theme.Back);
        float cy = Height / 2f, x0 = R, x1 = Width - R, h = LogicalToDeviceUnits(4);
        float xv = x0 + (_value - Min) / (float)Math.Max(1, Max - Min) * (x1 - x0);
        using (var b = new SolidBrush(Theme.CtlHover)) g.FillRectangle(b, x0, cy - h / 2, x1 - x0, h);
        using (var b = new SolidBrush(Theme.Accent)) g.FillRectangle(b, x0, cy - h / 2, xv - x0, h);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using (var b = new SolidBrush(Theme.Text)) g.FillEllipse(b, xv - R, cy - R, 2 * R, 2 * R);
        if (Focused && ShowFocusCues) ControlPaint.DrawFocusRectangle(g, ClientRectangle);
    }
}

// menus (clic droit + icone) avec les memes gris
sealed class MenuLook : ToolStripProfessionalRenderer
{
    public MenuLook() : base(new Colors()) { RoundedEdges = false; }
    protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e) { e.TextColor = e.Item.Enabled ? Theme.Text : Theme.Dim; base.OnRenderItemText(e); }
    protected override void OnRenderItemCheck(ToolStripItemImageRenderEventArgs e)
    {
        var r = e.ImageRectangle;
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        using var pen = new Pen(Theme.Text, 1.6f);
        e.Graphics.DrawLines(pen, [new PointF(r.X + r.Width * .25f, r.Y + r.Height * .52f), new PointF(r.X + r.Width * .43f, r.Y + r.Height * .70f), new PointF(r.X + r.Width * .78f, r.Y + r.Height * .30f)]);
    }
    sealed class Colors : ProfessionalColorTable
    {
        public override Color ToolStripDropDownBackground => Theme.Ctl;
        public override Color MenuItemSelected => Theme.CtlHover;
        public override Color MenuItemBorder => Theme.CtlHover;
        public override Color MenuBorder => Theme.Line;
        public override Color SeparatorDark => Theme.Line;
        public override Color SeparatorLight => Theme.Ctl;
        public override Color ImageMarginGradientBegin => Theme.Ctl;
        public override Color ImageMarginGradientMiddle => Theme.Ctl;
        public override Color ImageMarginGradientEnd => Theme.Ctl;
    }
}
