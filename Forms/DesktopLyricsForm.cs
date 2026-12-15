using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;
using YTPlayer.Utils;

namespace YTPlayer
{
    internal enum DesktopLyricCommand { None, Original, Translation, Pin, Close }

    /// <summary>
    /// A passive, unowned top-level window. It remains visible when the player
    /// is minimized and never joins the tab order or takes the foreground.
    /// Matching keyboard commands live in the player's Playback menu.
    /// </summary>
    internal sealed class DesktopLyricsForm : Form
    {
        private const int DefaultWidth = 752;
        private const int PanelHeight = 148;
        private const int HeaderHeight = 46;
        private const TextFormatFlags Single = TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix |
            TextFormatFlags.SingleLine | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis;
        private readonly ToolTip _tip = new ToolTip { ShowAlways = true, InitialDelay = 400 };
        private string _title = string.Empty;
        private string _primary = string.Empty;
        private string _secondary = string.Empty;
        private bool _hasOriginal, _hasTranslation, _original, _translation;
        private int _progressPixels;
        private DesktopLyricCommand _hover, _pressed;
        private bool _moving, _resizing;
        private Rectangle _startBounds;
        private Point _startPointer;
        private int _logicalWidth = DefaultWidth;
        internal event Action<DesktopLyricCommand>? Command;
        internal event Action<Point, int>? PlacementChanged;

        internal DesktopLyricsForm()
        {
            Name = "desktopLyrics";
            RefreshLanguage();
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            AutoScaleMode = AutoScaleMode.None;
            MinimizeBox = MaximizeBox = TabStop = false;
            SetStyle(ControlStyles.Selectable, false);
            DoubleBuffered = ResizeRedraw = true;
            DpiChanged += (_, _) => Place(Location, _logicalWidth);
        }

        protected override bool ShowWithoutActivation => true;

        // Form.TopMost both forces focus on first show and calls SetWindowPos
        // without SWP_NOACTIVATE on pin changes. Keep it off throughout.
        private bool _pinned = true;
        [System.ComponentModel.DefaultValue(true)]
        internal bool Pinned
        {
            get => _pinned;
            set
            {
                if (_pinned == value) return;
                if (IsHandleCreated && !SetWindowPos(Handle, new IntPtr(value ? -1 : -2), 0, 0, 0, 0,
                    0x0001 | 0x0002 | 0x0010 | 0x0200)) return; // NOSIZE | NOMOVE | NOACTIVATE | NOOWNERZORDER
                _pinned = value;
                Invalidate();
            }
        }

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern bool SetWindowPos(IntPtr window, IntPtr insertAfter, int x, int y, int width, int height, uint flags);

        protected override CreateParams CreateParams
        {
            get
            {
                var p = base.CreateParams;
                if (_pinned) p.ExStyle |= 0x00000008; // WS_EX_TOPMOST
                p.ExStyle |= 0x08000000 | 0x00000080; // WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW
                return p;
            }
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == 0x21) { m.Result = (IntPtr)3; return; } // WM_MOUSEACTIVATE -> MA_NOACTIVATE
            base.WndProc(ref m);
            if ((m.Msg == 0x7e || m.Msg == 0x1a) && IsHandleCreated && !IsDisposed)
            {
                // Display topology or taskbar work area changed.
                Place(Location, _logicalWidth);
                Invalidate();
            }
        }

        private int S(int px) => (int)Math.Round(px * DeviceDpi / 96d);
        private static Rectangle Constrain(Point point, Size size, Rectangle area)
        {
            int width = Math.Min(size.Width, area.Width), height = Math.Min(size.Height, area.Height);
            return new Rectangle(Math.Clamp(point.X, area.Left, area.Right - width),
                Math.Clamp(point.Y, area.Top, area.Bottom - height), width, height);
        }

        internal void Place(Point? saved, int? logicalWidth)
        {
            _logicalWidth = Math.Clamp(logicalWidth ?? DefaultWidth, 420, 1600);
            var screen = saved.HasValue ? Screen.FromPoint(saved.Value) : Screen.PrimaryScreen ?? Screen.FromPoint(Cursor.Position);
            Rectangle area = screen.WorkingArea;
            var size = new Size(S(_logicalWidth), S(PanelHeight));
            Point point = saved ?? new Point(area.Left + (area.Width - size.Width) / 2, area.Bottom - size.Height - S(38));
            Bounds = Constrain(point, size, area);
        }

        internal void SetFrame(string title, string primary, string secondary, bool hasOriginal, bool hasTranslation,
            bool original, bool translation)
        {
            _title = title;
            _primary = primary;
            _secondary = secondary;
            _hasOriginal = hasOriginal;
            _hasTranslation = hasTranslation;
            _original = original;
            _translation = translation;
            Invalidate();
        }

        internal void SetProgress(double position, double duration)
        {
            int pixels = duration > 0 && double.IsFinite(position) && double.IsFinite(duration)
                ? (int)Math.Round(Math.Clamp(position / duration, 0, 1) * (Width - S(48))) : 0;
            if (_progressPixels == pixels) return;
            _progressPixels = pixels;
            Invalidate(new Rectangle(0, Height - S(16), Width, S(16)));
        }

        private static GraphicsPath Rounded(RectangleF area, float radius)
        {
            var path = new GraphicsPath();
            float d = radius * 2;
            path.AddArc(area.Left, area.Top, d, d, 180, 90);
            path.AddArc(area.Right - d, area.Top, d, d, 270, 90);
            path.AddArc(area.Right - d, area.Bottom - d, d, d, 0, 90);
            path.AddArc(area.Left, area.Bottom - d, d, d, 90, 90);
            path.CloseFigure();
            return path;
        }

        protected override void OnSizeChanged(EventArgs e)
        {
            base.OnSizeChanged(e);
            if (Width < S(48) || Height < S(48)) return;
            using var shape = Rounded(ClientRectangle, S(19));
            Region = new Region(shape);
        }

        private Rectangle Box(DesktopLyricCommand action)
        {
            int left = Width - S(14 + 36 + 36);
            int buttonWidth = S(88);
            return action switch
            {
                DesktopLyricCommand.Close => new Rectangle(left + S(36), S(8), S(32), S(32)),
                DesktopLyricCommand.Pin => new Rectangle(left, S(8), S(32), S(32)),
                DesktopLyricCommand.Translation when _hasTranslation =>
                    new Rectangle(left - buttonWidth - S(8), S(10), buttonWidth, S(28)),
                DesktopLyricCommand.Original when _hasOriginal =>
                    new Rectangle(left - buttonWidth - S(8) - (_hasTranslation ? buttonWidth + S(6) : 0), S(10), buttonWidth, S(28)),
                _ => Rectangle.Empty
            };
        }

        private DesktopLyricCommand Hit(Point point)
        {
            for (var action = DesktopLyricCommand.Original; action <= DesktopLyricCommand.Close; action++)
                if (Box(action).Contains(point)) return action;
            return DesktopLyricCommand.None;
        }

        internal void RefreshLanguage()
        {
            Text = AccessibleName = L.T("YTPlayer desktop lyrics");
            Hover(_hover, force: true);
        }

        private void Hover(DesktopLyricCommand action, bool force = false)
        {
            if (!force && _hover == action) return;
            _hover = action;
            _tip.SetToolTip(this, action switch
            {
                DesktopLyricCommand.Close => L.T("Close desktop lyrics"),
                DesktopLyricCommand.Pin => Pinned ? L.T("Unpin") : L.T("Pin on top"),
                DesktopLyricCommand.Original => L.T("Original"),
                DesktopLyricCommand.Translation => L.T("Translation"),
                _ => string.Empty
            });
            Invalidate();
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left) return;
            _pressed = Hit(e.Location);
            _resizing = e.X >= Width - S(10);
            _moving = !_resizing && _pressed == DesktopLyricCommand.None;
            _startBounds = Bounds;
            _startPointer = PointToScreen(e.Location);
            Capture = true;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if ((_moving || _resizing) && Capture)
            {
                var point = PointToScreen(e.Location);
                var area = Screen.FromPoint(_moving ? point : Location).WorkingArea;
                int dx = point.X - _startPointer.X, dy = point.Y - _startPointer.Y;
                if (_resizing)
                {
                    _logicalWidth = Math.Clamp((int)Math.Round((_startBounds.Width + dx) * 96d / DeviceDpi), 420, 1600);
                    Width = Math.Min(S(_logicalWidth), area.Right - Left);
                }
                else
                    Bounds = Constrain(new Point(_startBounds.X + dx, _startBounds.Y + dy), Size, area);
                return;
            }
            Hover(Hit(e.Location));
            Cursor = _hover != DesktopLyricCommand.None ? Cursors.Hand :
                e.X >= Width - S(10) ? Cursors.SizeWE : Cursors.SizeAll;
        }

        protected override void OnMouseLeave(EventArgs e) { Hover(DesktopLyricCommand.None); base.OnMouseLeave(e); }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (e.Button != MouseButtons.Left) return;
            var command = _pressed;
            bool repositioned = (_moving || _resizing) && Bounds != _startBounds;
            _moving = _resizing = false;
            _pressed = DesktopLyricCommand.None;
            Capture = false;
            if (repositioned) PlacementChanged?.Invoke(Location, _logicalWidth);
            if (command != DesktopLyricCommand.None && Hit(e.Location) == command)
            {
                Hover(DesktopLyricCommand.None);
                Command?.Invoke(command);
            }
        }

        protected override void OnMouseCaptureChanged(EventArgs e)
        {
            if (!Capture)
            {
                _moving = _resizing = false;
                _pressed = DesktopLyricCommand.None;
            }
            base.OnMouseCaptureChanged(e);
        }

        private Font PanelFont(int pixels, bool bold = false) => new Font("Microsoft YaHei UI",
            S(pixels), bold ? FontStyle.Bold : FontStyle.Regular, GraphicsUnit.Pixel);

        protected override void OnPaint(PaintEventArgs e)
        {
            if (Width < S(64) || Height < S(48)) return;
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            bool highContrast = ThemeManager.IsHighContrast;
            Color background = highContrast ? SystemColors.Window : Color.FromArgb(17, 32, 29);
            Color surface = highContrast ? SystemColors.Window : Color.FromArgb(27, 50, 44);
            Color foreground = highContrast ? SystemColors.WindowText : Color.FromArgb(245, 251, 246);
            Color secondary = highContrast ? foreground : Color.FromArgb(192, 219, 206);
            Color accent = highContrast ? SystemColors.Highlight : Color.FromArgb(143, 235, 182);
            Color onAccent = highContrast ? SystemColors.HighlightText : Color.FromArgb(14, 55, 36);
            Color outline = highContrast ? foreground : Color.FromArgb(67, 93, 83);
            using var fill = new LinearGradientBrush(ClientRectangle, surface, background, 32f);
            g.FillRectangle(fill, ClientRectangle);
            using var stroke = new Pen(outline, Math.Max(1, S(1)));
            using var border = Rounded(new RectangleF(.5f, .5f, Width - 1, Height - 1), S(18));
            g.DrawPath(stroke, border);

            // Five bars echo the player's green audio controls.
            using var accentPen = new Pen(accent, S(3)) { StartCap = LineCap.Round, EndCap = LineCap.Round };
            int index = 0;
            foreach (int half in new[] { 3, 7, 10, 5, 2 })
            {
                int x = S(23 + index++ * 5);
                g.DrawLine(accentPen, x, S(24 - half), x, S(24 + half));
            }
            using var title = PanelFont(14);
            using var button = PanelFont(13, true);
            int right = Width - S(16);
            for (var action = DesktopLyricCommand.Close; action >= DesktopLyricCommand.Original; action--)
            {
                Rectangle box = Box(action);
                if (box.IsEmpty) continue;
                bool active = action == DesktopLyricCommand.Original ? _original :
                    action == DesktopLyricCommand.Translation ? _translation : action == DesktopLyricCommand.Pin && Pinned;
                bool language = action == DesktopLyricCommand.Original || action == DesktopLyricCommand.Translation;
                Color ink = active ? onAccent : foreground;
                using var shape = Rounded(box, S(10));
                if (active || action == _hover)
                {
                    using var back = new SolidBrush(active ? accent : highContrast ? SystemColors.Highlight : outline);
                    g.FillPath(back, shape);
                    if (highContrast) ink = onAccent;
                }
                if (language || action == _hover)
                {
                    using var edge = new Pen(action == _hover ? foreground : active ? accent : outline, S(1));
                    g.DrawPath(edge, shape);
                }
                if (language)
                {
                    string caption = action == DesktopLyricCommand.Original ? L.T("Original") : L.T("Translation");
                    TextRenderer.DrawText(g, caption, button, box, ink, Single | TextFormatFlags.HorizontalCenter);
                }
                else
                {
                    using var icon = new Pen(ink, S(2)) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
                    Point P(int x, int y) => new Point(box.Left + S(16 + x), box.Top + S(16 + y));
                    if (action == DesktopLyricCommand.Pin)
                    {
                        g.DrawLines(icon, new[] { P(-5, -7), P(5, -7), P(4, -6), P(4, -2), P(7, 2), P(-7, 2),
                            P(-4, -2), P(-4, -6), P(-5, -7) });
                        g.DrawLine(icon, P(0, 2), P(0, 8));
                    }
                    else
                    {
                        g.DrawLine(icon, P(-5, -5), P(5, 5));
                        g.DrawLine(icon, P(5, -5), P(-5, 5));
                    }
                }
                right = box.Left;
            }
            if (right > S(76))
                TextRenderer.DrawText(g, _title, title, new Rectangle(S(57), S(6), right - S(70), S(36)), secondary, Single);
            bool two = !string.IsNullOrWhiteSpace(_secondary);
            DrawLine(g, _primary, new Rectangle(S(20), S(HeaderHeight), Width - S(40), S(two ? 46 : 78)), 30, true, foreground);
            if (two) DrawLine(g, _secondary, new Rectangle(S(20), S(92), Width - S(40), S(36)), 20, false, secondary);

            int start = S(24), end = Width - S(24), y = Height - S(11);
            stroke.Width = S(2);
            g.DrawLine(stroke, start, y, end, y);
            if (_progressPixels > 0) g.DrawLine(accentPen, start, y, Math.Min(end, start + _progressPixels), y);
        }

        private void DrawLine(Graphics g, string text, Rectangle area, int fontSize, bool bold, Color color)
        {
            if (string.IsNullOrWhiteSpace(text)) return;
            using var font = PanelFont(fontSize, bold);
            var bounds = new Size(int.MaxValue, int.MaxValue);
            const TextFormatFlags measure = TextFormatFlags.SingleLine | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix;
            int width = TextRenderer.MeasureText(g, text, font, bounds, measure).Width;
            var flags = Single | TextFormatFlags.HorizontalCenter;
            if (width <= area.Width)
            {
                TextRenderer.DrawText(g, text, font, area, color, flags);
                return;
            }
            int reduced = Math.Max(14, (int)(fontSize * (double)area.Width / width));
            using var smaller = PanelFont(reduced, bold);
            if (TextRenderer.MeasureText(g, text, smaller, bounds, measure).Width > area.Width && area.Height >= smaller.Height * 2)
                flags = (flags & ~TextFormatFlags.SingleLine) | TextFormatFlags.WordBreak;
            TextRenderer.DrawText(g, text, smaller, area, color, flags);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) _tip.Dispose();
            base.Dispose(disposing);
        }
    }
}
