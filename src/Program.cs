using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;
using Srv = WuWaSwitch.Region;

namespace WuWaSwitch
{
    internal static class Palette
    {
        public static readonly Color BgTop = Color.FromArgb(11, 15, 29);
        public static readonly Color BgBottom = Color.FromArgb(6, 9, 19);
        public static readonly Color Text = Color.FromArgb(242, 246, 253);
        public static readonly Color TextSoft = Color.FromArgb(184, 195, 216);
        public static readonly Color Muted = Color.FromArgb(135, 148, 172);
        public static readonly Color Faint = Color.FromArgb(78, 92, 119);
        public static readonly Color Amber = Color.FromArgb(255, 188, 112);
        public static readonly Color Success = Color.FromArgb(102, 230, 174);
        public static readonly Color Danger = Color.FromArgb(245, 112, 112);
        public static readonly Color CnA = Color.FromArgb(255, 132, 112);
        public static readonly Color CnB = Color.FromArgb(255, 190, 118);
        public static readonly Color GlA = Color.FromArgb(69, 220, 207);
        public static readonly Color GlB = Color.FromArgb(100, 166, 255);

        public static Color Alpha(Color color, int alpha)
        {
            if (alpha < 0) alpha = 0;
            if (alpha > 255) alpha = 255;
            return Color.FromArgb(alpha, color.R, color.G, color.B);
        }

        public static Color Mix(Color a, Color b, float amount)
        {
            if (amount < 0f) amount = 0f;
            if (amount > 1f) amount = 1f;
            return Color.FromArgb(
                (int)Math.Round(a.A + (b.A - a.A) * amount),
                (int)Math.Round(a.R + (b.R - a.R) * amount),
                (int)Math.Round(a.G + (b.G - a.G) * amount),
                (int)Math.Round(a.B + (b.B - a.B) * amount));
        }
    }

    internal static class Fonts
    {
        public static readonly Font Brand = Make("Microsoft YaHei UI", 23f, FontStyle.Bold);
        public static readonly Font Micro = Make("Bahnschrift", 9f, FontStyle.Regular);
        public static readonly Font Section = Make("Microsoft YaHei UI", 22f, FontStyle.Bold);
        public static readonly Font Hint = Make("Microsoft YaHei UI", 13f, FontStyle.Regular);
        public static readonly Font Locale = Make("Microsoft YaHei UI", 11.5f, FontStyle.Bold);
        public static readonly Font CardTitle = Make("Microsoft YaHei UI", 46f, FontStyle.Bold);
        public static readonly Font CardSub = Make("Microsoft YaHei UI", 14f, FontStyle.Regular);
        public static readonly Font Badge = Make("Microsoft YaHei UI", 11f, FontStyle.Bold);
        public static readonly Font StatLabel = Make("Microsoft YaHei UI", 12f, FontStyle.Regular);
        public static readonly Font StatValue = Make("Microsoft YaHei UI", 21f, FontStyle.Bold);
        public static readonly Font Indicator = Make("Microsoft YaHei UI", 12f, FontStyle.Regular);
        public static readonly Font StatusTitle = Make("Microsoft YaHei UI", 15f, FontStyle.Bold);
        public static readonly Font StatusDetail = Make("Microsoft YaHei UI", 12.2f, FontStyle.Regular);
        public static readonly Font Button = Make("Microsoft YaHei UI", 17f, FontStyle.Bold);
        public static readonly Font SmallButton = Make("Microsoft YaHei UI", 13.5f, FontStyle.Bold);
        public static readonly Font Footer = Make("Microsoft YaHei UI", 11f, FontStyle.Regular);
        public static readonly Font FooterBold = Make("Microsoft YaHei UI", 10.5f, FontStyle.Bold);
        public static readonly Font Code = Make("Microsoft YaHei UI", 12f, FontStyle.Bold);
        public static readonly Font CodeExpiry = Make("Microsoft YaHei UI", 10.5f, FontStyle.Regular);

        private static Font Make(string family, float pixels, FontStyle style)
        {
            try { return new Font(family, pixels, style, GraphicsUnit.Pixel); }
            catch { return new Font(FontFamily.GenericSansSerif, pixels, style, GraphicsUnit.Pixel); }
        }
    }

    internal static class Draw
    {
        public static GraphicsPath RoundRect(float x, float y, float w, float h, float radius)
        {
            float r = Math.Min(radius, Math.Min(w, h) / 2f);
            float d = r * 2f;
            GraphicsPath path = new GraphicsPath();
            if (r <= 0.01f)
            {
                path.AddRectangle(new RectangleF(x, y, w, h));
                return path;
            }
            path.AddArc(x, y, d, d, 180f, 90f);
            path.AddArc(x + w - d, y, d, d, 270f, 90f);
            path.AddArc(x + w - d, y + h - d, d, d, 0f, 90f);
            path.AddArc(x, y + h - d, d, d, 90f, 90f);
            path.CloseFigure();
            return path;
        }

        public static GraphicsPath RoundRect(RectangleF rect, float radius)
        {
            return RoundRect(rect.X, rect.Y, rect.Width, rect.Height, radius);
        }

        public static void FillRounded(Graphics g, RectangleF rect, float radius, Color color)
        {
            using (GraphicsPath path = RoundRect(rect, radius))
            using (SolidBrush brush = new SolidBrush(color))
                g.FillPath(brush, path);
        }

        public static void StrokeRounded(Graphics g, RectangleF rect, float radius, Color color, float width)
        {
            using (GraphicsPath path = RoundRect(rect, radius))
            using (Pen pen = new Pen(color, width))
                g.DrawPath(pen, path);
        }

        public static void FillGlow(Graphics g, float cx, float cy, float radius, Color color, int centerAlpha)
        {
            if (centerAlpha <= 0) return;
            using (GraphicsPath path = new GraphicsPath())
            {
                path.AddEllipse(cx - radius, cy - radius, radius * 2f, radius * 2f);
                using (PathGradientBrush brush = new PathGradientBrush(path))
                {
                    brush.CenterPoint = new PointF(cx, cy);
                    brush.CenterColor = Palette.Alpha(color, centerAlpha);
                    brush.SurroundColors = new Color[] { Palette.Alpha(color, 0) };
                    g.FillPath(brush, path);
                }
            }
        }

        public static void Text(Graphics g, string text, Font font, Color color, float x, float y)
        {
            using (SolidBrush brush = new SolidBrush(color))
                g.DrawString(text, font, brush, new PointF(x, y), StringFormat.GenericTypographic);
        }

        public static void TextRight(Graphics g, string text, Font font, Color color, float right, float y)
        {
            float width = g.MeasureString(text, font, 2000, StringFormat.GenericTypographic).Width;
            Text(g, text, font, color, right - width, y);
        }

        public static void TextCenter(Graphics g, string text, Font font, Color color, RectangleF rect)
        {
            using (SolidBrush brush = new SolidBrush(color))
            using (StringFormat format = new StringFormat(StringFormat.GenericTypographic))
            {
                format.Alignment = StringAlignment.Center;
                format.LineAlignment = StringAlignment.Center;
                format.FormatFlags |= StringFormatFlags.NoWrap;
                g.DrawString(text, font, brush, rect, format);
            }
        }

        public static void Spaced(Graphics g, string text, Font font, Color color, float x, float y, float spacing)
        {
            using (SolidBrush brush = new SolidBrush(color))
            {
                foreach (char ch in text)
                {
                    string part = ch.ToString();
                    g.DrawString(part, font, brush, new PointF(x, y), StringFormat.GenericTypographic);
                    x += g.MeasureString(part, font, 100, StringFormat.GenericTypographic).Width + spacing;
                }
            }
        }
    }

    internal sealed class Presentation
    {
        public bool Enabled;
        public bool UpdateEnabled;
        public bool PredownloadEnabled;
        public bool UpdateMode;
        public string ButtonText;
        public string StatusTitle;
        public string StatusDetail;
        public Color Accent;
        public Color ButtonA;
        public Color ButtonB;
        public bool Pulse;
        public bool KillMode;
    }

    internal sealed class MainForm : Form
    {
        private const float BaseW = 1280f;
        private const float BaseH = 760f;
        private Manager _manager;
        private BackgroundDock _backgroundDock;
        private PredownloadForm _predownloadForm;
        private readonly float _scale;
        private ManagerStatus _status;
        private Srv _selected = Srv.Global;
        private bool _selectionInitialized;
        private bool _autoFollowActive = true;
        private readonly System.Windows.Forms.Timer _timer;
        private readonly Stopwatch _clock = Stopwatch.StartNew();
        private double _lastFrame;
        private double _lastPoll = -10;
        private double _lastDeep = -10;
        private double _lastPaint = -10;
        private readonly float[] _hoverAnim = new float[2];
        private readonly float[] _selectAnim = new float[2];
        private float _buttonHoverAnim;
        private float _buttonPressAnim;
        private float _predownloadHoverAnim;
        private float _predownloadPressAnim;
        private float _gachaHoverAnim;
        private float _launcherHoverAnim;
        private bool _hoverLauncher;
        private float _accountHoverAnim;
        private float _closeHoverAnim;
        private float _minHoverAnim;
        private int _hoverCard = -1;
        private bool _hoverButton;
        private bool _pressButton;
        private bool _hoverPredownload;
        private bool _pressPredownload;
        private bool _hoverGacha;
        private bool _hoverAccount;
        private bool _hoverClose;
        private bool _hoverMin;
        private bool _busy;
        private string _busyText = "";
        private string _busyDetail = "";
        private string _notice = "";
        private double _noticeUntil;
        private readonly Bitmap _appIcon;
        private readonly Icon _windowIcon;
        private BackgroundAnimation _bgAnim;
        private bool _bgAnimTried;
        private readonly object _bgSync = new object();
        private OfficialIndex _bgPendingIndex;
        private bool _bgWorkerRunning;
        private volatile bool _bgStop;
        private readonly Bitmap _iconEnergy;
        private readonly Bitmap _iconLiveness;
        private readonly Bitmap _iconStore;
        private readonly Bitmap _iconPass;
        private List<LauncherAccountSession> _accountSessions = new List<LauncherAccountSession>();
        private readonly Dictionary<string, LiveAccountSnapshot> _accountSnapshots = new Dictionary<string, LiveAccountSnapshot>();
        private readonly Dictionary<string, string> _accountErrors = new Dictionary<string, string>();
        private bool _accountBusy;
        private DateTime _accountLastAttemptUtc = DateTime.MinValue;
        private DateTime _accountLastSuccessUtc = DateTime.MinValue;
        private float _accountRefreshHoverAnim;
        private bool _hoverAccountRefresh;
        private float _settingsHoverAnim;
        private bool _hoverSettings;
        private float _cleanupHoverAnim;
        private bool _hoverCleanup;
        private readonly Dictionary<Srv, string> _launchTierPreferences = new Dictionary<Srv, string>();
        private readonly Dictionary<string, TierIntegrity> _integrity = new Dictionary<string, TierIntegrity>();
        private bool _integrityBusy;
        private DateTime _lastIntegrityUtc = DateTime.MinValue;
        private DateTime _integrityVerifiedUtc = DateTime.MinValue;
        private int _integrityGeneration;
        private bool _integrityRestart;
        private Dictionary<string, string> _integrityCheckFingerprints;
        private const double IntegrityRefreshSeconds = 300.0;
        private string _updateHint = "";
        private bool _updateBadge;
        private bool _updateCheckDone;
        private string _liveVersion = "";
        private string _localVersion = "";
        private bool _predownloadVisible = true;
        private bool _predownloadComplete;
        private bool _previewForceUpdateMode;
        private bool _updateCheckBusy;
        private DateTime _lastUpdateCheckUtc = DateTime.MinValue;
        private int _updateCheckSeq;
        private const double UpdateCheckSeconds = 60.0;
        private readonly float[] _tierHoverAnim = new float[6];
        private int _hoverTier = -1;
        private const double AccountAutoRefreshSeconds = 300.0;
        private readonly List<Star> _stars = new List<Star>();
        private readonly RectangleF _cnRect = new RectangleF(44f, 268f, 584f, 336f);
        private readonly RectangleF _glRect = new RectangleF(652f, 268f, 584f, 336f);
        private readonly RectangleF _predownloadRect = new RectangleF(780f, 624f, 76f, 74f);
        private readonly RectangleF _primaryRect = new RectangleF(996f, 624f, 240f, 74f);
        private readonly RectangleF _launcherRect = new RectangleF(866f, 634f, 120f, 54f);
        private const float HeaderRightEdge = 1124f;
        private const float HeaderPillGap = 8f;
        private const float HeaderButtonGap = 8f;
        private RectangleF _gachaRect = new RectangleF(782f, 30f, 118f, 36f);
        private readonly RectangleF _accountRect = new RectangleF(624f, 30f, 124f, 36f);
        private RectangleF _settingsRect = new RectangleF(678f, 30f, 96f, 36f);
        private RectangleF _cleanupRect = new RectangleF(566f, 30f, 104f, 36f);
        private readonly RectangleF _closeRect = new RectangleF(1224f, 25f, 40f, 40f);
        private readonly RectangleF _minRect = new RectangleF(1180f, 25f, 40f, 40f);
        private readonly RectangleF _statusRect = new RectangleF(44f, 624f, 726f, 74f);
        private readonly RectangleF _homeAccountRect = new RectangleF(44f, 88f, 1192f, 116f);
        private readonly RectangleF _homeAccountRefreshRect = new RectangleF(1168f, 124f, 46f, 46f);
        // Pure HD wallpaper mode: one fixed eye-only toggle at the top right hides all cards/content.
        private bool _cardsHidden;
        private bool _hoverPure;
        private float _pureHoverAnim;
        private readonly RectangleF _pureRect = new RectangleF(1132f, 27f, 36f, 36f);
        // Latest redeem code per server card, click to copy.
        private RedeemCodeSnapshot _redeemSnapshot;
        private readonly IRedeemCodeTransport _redeemTransport = new HttpRedeemCodeTransport();
        private bool _redeemBusy;
        private DateTime _lastRedeemFetchUtc = DateTime.MinValue;
        private const double RedeemRefreshSeconds = 1800.0;
        private int _hoverRedeem = -1;
        private int _pressRedeem = -1;
        private int _copiedRedeem = -1;
        private DateTime _copiedRedeemUntilUtc = DateTime.MinValue;

        /// <summary>The primary button keeps its slot; predownload and launcher sit to its left.</summary>
        private RectangleF PrimaryRect
        {
            get { return _primaryRect; }
        }

        private sealed class Star
        {
            public float X, Y, Radius, Alpha, Phase, Speed;
            public int Tint;
        }

        public MainForm()
        {
            _manager = new Manager(ManagerOptions.Defaults());
            using (Graphics screen = Graphics.FromHwnd(IntPtr.Zero))
                _scale = Math.Max(1f, screen.DpiX / 96f);
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint |
                ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.CenterScreen;
            ClientSize = new Size((int)Math.Round(BaseW * _scale), (int)Math.Round(BaseH * _scale));
            AutoScaleMode = AutoScaleMode.None;
            Text = "鸣潮 · 双服切换台";
            BackColor = Palette.BgBottom;
            KeyPreview = true;
            DoubleBuffered = true;
            _timer = new System.Windows.Forms.Timer();
            _timer.Interval = 40;
            _timer.Tick += OnTimerTick;
            try
            {
                Assembly asm = Assembly.GetExecutingAssembly();
                using (Stream iconStream = asm.GetManifestResourceStream("WuWaSwitch.app.ico"))
                {
                    if (iconStream != null) _windowIcon = new Icon(iconStream);
                }
                using (Stream imageStream = asm.GetManifestResourceStream("WuWaSwitch.app-icon.png"))
                {
                    if (imageStream != null)
                    {
                        using (Image temp = Image.FromStream(imageStream))
                            _appIcon = new Bitmap(temp);
                    }
                }
                _iconEnergy = LoadAccountIcon(asm, "WuWaSwitch.account.energy.png");
                _iconLiveness = LoadAccountIcon(asm, "WuWaSwitch.account.liveness.png");
                _iconStore = LoadAccountIcon(asm, "WuWaSwitch.account.stored.png");
                _iconPass = LoadAccountIcon(asm, "WuWaSwitch.account.battlepass.png");
            }
            catch { }
            if (_windowIcon != null) Icon = _windowIcon;
            Random random = new Random(20261220);
            for (int i = 0; i < 74; i++)
            {
                Star star = new Star();
                star.X = (float)random.NextDouble() * BaseW;
                star.Y = (float)random.NextDouble() * 666f;
                star.Radius = 0.55f + (float)random.NextDouble() * 1.25f;
                star.Alpha = 0.12f + (float)random.NextDouble() * 0.38f;
                star.Phase = (float)random.NextDouble() * 6.28318f;
                star.Speed = 0.35f + (float)random.NextDouble() * 1.1f;
                star.Tint = random.Next(0, 4);
                _stars.Add(star);
            }
            LoadLaunchTierPreferences();
            _redeemSnapshot = RedeemCodeCatalog.Load(RedeemCodeCatalog.CachePath(_manager.Options));
            RefreshStatus(true);
            SeedHomeAccountCache();
            _timer.Start();
            Shown += delegate { StartUpdateCheck(); StartRedeemRefresh(true); };
        }

        private static Bitmap LoadAccountIcon(Assembly assembly, string resourceName)
        {
            using (Stream stream = assembly.GetManifestResourceStream(resourceName))
            {
                if (stream == null) return null;
                using (Image image = Image.FromStream(stream))
                    return new Bitmap(image);
            }
        }

        private void LoadLaunchTierPreferences()
        {
            _launchTierPreferences.Clear();
            try
            {
                AppSettings saved = AppSettingsStore.TryLoad(ManagerOptions.CreateUnconfiguredDefaults());
                if (saved == null) return;
                string cn = ResourceTierScanner.NormalizeTier(saved.ChinaLaunchTier);
                string gl = ResourceTierScanner.NormalizeTier(saved.GlobalLaunchTier);
                if (cn != null) _launchTierPreferences[Srv.China] = cn;
                if (gl != null) _launchTierPreferences[Srv.Global] = gl;
            }
            catch { }
        }

        private void StartRedeemRefresh(bool force)
        {
            if (_redeemBusy) return;
            if (!force && (DateTime.UtcNow - _lastRedeemFetchUtc).TotalSeconds < RedeemRefreshSeconds) return;
            _redeemBusy = true;
            _lastRedeemFetchUtc = DateTime.UtcNow;
            string cachePath = RedeemCodeCatalog.CachePath(_manager.Options);
            ThreadPool.QueueUserWorkItem(delegate(object state)
            {
                RedeemCodeSnapshot fresh = RedeemCodeCatalog.Fetch(RedeemCodeCatalog.SourceUrl, _redeemTransport);
                if (String.IsNullOrEmpty(fresh.Error))
                {
                    try { RedeemCodeCatalog.Save(cachePath, fresh); } catch { }
                }
                try
                {
                    BeginInvoke(new Action(delegate
                    {
                        _redeemBusy = false;
                        if (String.IsNullOrEmpty(fresh.Error)) _redeemSnapshot = fresh;
                        else if (_redeemSnapshot == null || _redeemSnapshot.Codes.Count == 0) _redeemSnapshot = fresh;
                        Invalidate();
                    }));
                }
                catch { _redeemBusy = false; }
            });
        }

        private RectangleF RedeemRectFor(Srv region)
        {
            RectangleF card = region == Srv.China ? _cnRect : _glRect;
            return new RectangleF(card.Right - 24f - 224f, card.Top + 62f, 224f, 42f);
        }

        private RedeemCodeEntry VisibleRedeemFor(Srv region)
        {
            return RedeemCodeCatalog.LatestVisible(_redeemSnapshot, region, DateTime.UtcNow);
        }

        private void ToggleCardsHidden()
        {
            _cardsHidden = !_cardsHidden;
            if (_cardsHidden)
            {
                _hoverCard = -1;
                _hoverButton = false;
                _hoverPredownload = false;
                _hoverTier = -1;
                _hoverRedeem = -1;
            }
            Invalidate();
        }

        private void CopyRedeem(Srv region)
        {
            RedeemCodeEntry entry = VisibleRedeemFor(region);
            if (entry == null) return;
            bool copied = false;
            try { Clipboard.SetText(entry.Code); copied = true; }
            catch
            {
                try { Clipboard.SetDataObject(entry.Code, true); copied = true; } catch { }
            }
            if (!copied) return;
            _copiedRedeem = IndexOf(region);
            _copiedRedeemUntilUtc = DateTime.UtcNow.AddSeconds(2.5);
            Invalidate();
        }

        private static string[] LaunchTierNames { get { return new string[] { "uhd", "hd", "sd" }; } }

        private bool TierAvailable(Srv region, string tier)
        {
            RegionSnapshotInfo info = _status != null ? _status.For(region) : null;
            if (info == null) return false;
            string normalized = ResourceTierScanner.NormalizeTier(tier);
            if (normalized == null) return false;
            TierIntegrity report = IntegrityFor(region, normalized);
            if (report != null && report.Checked && !report.Complete) return false;
            if (info.InstalledTiers != null && info.InstalledTiers.Count > 0)
                return info.InstalledTiers.Any(t => String.Equals(t, normalized, StringComparison.OrdinalIgnoreCase));
            return String.Equals(ResourceTierScanner.NormalizeTier(info.ResourceTier), normalized, StringComparison.Ordinal);
        }

        private string GetLaunchTier(Srv region)
        {
            RegionSnapshotInfo info = _status != null ? _status.For(region) : null;
            string preferred = info == null ? null : ResourceTierScanner.NormalizeTier(info.ResourceTier);
            string chosen;
            if (_launchTierPreferences.TryGetValue(region, out chosen) && TierAvailable(region, chosen)) return chosen;
            if (preferred != null && TierAvailable(region, preferred)) return preferred;
            if (info != null && info.InstalledTiers != null)
                foreach (string value in info.InstalledTiers)
                {
                    string tier = ResourceTierScanner.NormalizeTier(value);
                    if (tier != null && TierAvailable(region, tier)) return tier;
                }
            // Nothing passed verification: still point at the user's selected/installed tier
            // instead of pretending UHD, so cards, version checks and launch errors stay accurate.
            string fallback = ResourceTierScanner.NormalizeTier(chosen);
            if (fallback != null) return fallback;
            if (preferred != null) return preferred;
            if (info != null && info.InstalledTiers != null)
                foreach (string value in info.InstalledTiers)
                {
                    fallback = ResourceTierScanner.NormalizeTier(value);
                    if (fallback != null) return fallback;
                }
            return "uhd";
        }

        // Version checks follow the tier actually installed in the client (config/scan).
        // Using GetLaunchTier here used to fall back to UHD when HD had unverified files,
        // reporting "未登记" and offering an update even though HD 4.0.0 was installed.
        private string GetVersionTier(Srv region)
        {
            RegionSnapshotInfo info = _status != null ? _status.For(region) : null;
            if (info != null)
            {
                string preferred = ResourceTierScanner.NormalizeTier(info.ResourceTier);
                if (preferred != null) return preferred;
                if (info.InstalledTiers != null)
                    foreach (string value in info.InstalledTiers)
                    {
                        string tier = ResourceTierScanner.NormalizeTier(value);
                        if (tier != null) return tier;
                    }
            }
            return GetLaunchTier(region);
        }

        private void SaveLaunchTierPreferences()
        {
            try
            {
                ManagerOptions options = ManagerOptions.CreateUnconfiguredDefaults();
                AppSettings settings = AppSettings.FromOptions(ManagerOptions.Defaults());
                string tier;
                settings.ChinaLaunchTier = _launchTierPreferences.TryGetValue(Srv.China, out tier) ? (tier ?? "") : "";
                settings.GlobalLaunchTier = _launchTierPreferences.TryGetValue(Srv.Global, out tier) ? (tier ?? "") : "";
                AppSettingsStore.WriteFile(options, settings);
            }
            catch (Exception ex) { _manager.Log("UI TIER preference save failed: " + ex.Message); }
        }

        private RectangleF[] LaunchTierRects(Srv region)
        {
            RectangleF card = region == Srv.China ? _cnRect : _glRect;
            float x = card.Right - 24f - 156f;
            float y = card.Top + 272f;
            RectangleF[] rects = new RectangleF[3];
            for (int i = 0; i < 3; i++) rects[i] = new RectangleF(x + i * 54f, y, 48f, 24f);
            return rects;
        }

        private bool HitLaunchTier(PointF p, out Srv region, out string tier)
        {
            foreach (Srv candidate in new Srv[] { Srv.China, Srv.Global })
            {
                RectangleF[] rects = LaunchTierRects(candidate);
                for (int i = 0; i < 3; i++)
                    if (rects[i].Contains(p)) { region = candidate; tier = LaunchTierNames[i]; return true; }
            }
            region = Srv.China; tier = "";
            return false;
        }

        private void SelectLaunchTier(Srv region, string tier)
        {
            RegionSnapshotInfo info = _status != null ? _status.For(region) : null;
            string normalized = ResourceTierScanner.NormalizeTier(tier);
            if (normalized == null) return;
            if (!TierAvailable(region, normalized))
            {
                OfferTierDownload(region, normalized, info);
                return;
            }
            string old;
            if (_launchTierPreferences.TryGetValue(region, out old) && old == normalized) return;
            _launchTierPreferences[region] = normalized;
            SaveLaunchTierPreferences();
            _manager.Log("UI TIER launch " + Regions.Key(region) + " selected=" + normalized + " argument=-krqlv=" + normalized);
            if (region == _selected) RefreshSelectionDependentChecks();
            else Invalidate();
        }

        // A tier button doubles as a download entry: when the official resource pack is
        // missing, offer to fetch it through the same channel the official launcher uses.
        private void OfferTierDownload(Srv region, string tier, RegionSnapshotInfo info)
        {
            if (_busy) return;
            string upper = tier.ToUpperInvariant();
            string installed = (info != null && info.InstalledTiers != null)
                ? String.Join(" / ", info.InstalledTiers.Select(t => t.ToUpperInvariant()).ToArray()) : "无";
            string experimental = region == Srv.Global && tier != "hd"
                ? "\n\n注意：国际服官方仅验证 HD，" + upper + " 属于实验性档位（复用官方清单，不保证兼容）。"
                : "";
            TierIntegrity report = IntegrityFor(region, tier);
            bool partial = report != null && report.Checked && !report.Complete;
            string state = partial
                ? Regions.DisplayName(region) + "的 " + upper + " 资源已下载一部分，但未通过官方清单完整性校验：" + report.Summary +
                    "，待补 " + ResourcePackDownloader.FormatBytes(report.MissingBytes) + "。"
                : Regions.DisplayName(region) + "客户端当前只扫描到 " + installed + " 资源";
            string action = partial ? "补全" : "下载";
            DialogResult answer = ModernMessageBox.Show(this,
                state + "，不能以 -krqlv=" + tier + " 启动。\n\n" +
                "是否现在用本工具内置的官方资源通道" + action + " " + upper + " 资源包？\n" +
                "· 按官方 index.json 清单逐项校验，只补缺失/大小不符的文件\n" +
                "· 数据来源：官方启动器 KRApp.conf → index.json → 官方清单，逐文件校验 MD5\n" +
                "· 只写入 " + upper + " 自己的资源目录，不改动已安装的其它档位与游戏文件\n" +
                "· 可能需要数十 GB 磁盘空间和较长时间，期间请勿关闭工具或启动游戏\n" +
                "· 请完全退出游戏与官方启动器后再开始" + experimental,
                action + " " + upper + " 画质资源", MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2);
            if (answer != DialogResult.Yes) return;
            SetBusy("正在准备 " + upper + " 资源下载…");
            _busyDetail = "正在读取官方 index.json 与 " + upper + " 分包清单…";
            Thread worker = new Thread(delegate() { DownloadTierWorker(region, tier); });
            worker.IsBackground = true;
            worker.Start();
        }

        private OfficialIndex LoadOfficialIndex(Srv region, ManagerOptions options)
        {
            string clientDir = ResourcePackPlanner.ResolveClientDir(options, region);
            string appId = ResourcePackPlanner.LocalAppId(clientDir);
            if (String.IsNullOrEmpty(appId)) appId = region == Srv.China ? "10003" : "50004";
            OfficialChannel channel = OfficialChannelReader.Read(options.LauncherDir(region), appId);
            return ResourcePackPlanner.FetchIndex(channel);
        }

        private string ManifestCacheDir()
        {
            try
            {
                string appRoot = _manager.Options.AppRoot;
                return String.IsNullOrEmpty(appRoot) ? null : Path.Combine(appRoot, "cache", "manifests");
            }
            catch { return null; }
        }

        private static TierIntegrity FailedTierReport(string tier, string error)
        {
            TierIntegrity report = new TierIntegrity();
            report.Tier = ResourcePackPlanner.NormalizeTier(tier);
            report.Checked = false;
            report.Error = String.IsNullOrEmpty(error) ? "校验失败" : error;
            report.CheckedUtc = DateTime.UtcNow;
            return report;
        }

        private Func<string, byte[]> ManifestFetchFor(OfficialIndex index, string tier, string cacheDir)
        {
            PackInfo pack = index == null ? null : index.Pack(tier);
            string expectedMd5 = pack == null ? "" : pack.IndexFileMd5;
            return delegate(string url)
            {
                return ResourceManifestCache.FetchOrLoad(cacheDir, url, expectedMd5, null);
            };
        }

        private void StartIntegrityCheck()
        {
            if (IsDisposed || !IsHandleCreated) return;
            if (_integrityBusy) { _integrityRestart = true; return; }
            _integrityBusy = true;
            _integrityRestart = false;
            _lastIntegrityUtc = DateTime.UtcNow;
            _integrityCheckFingerprints = BuildIntegrityFingerprints();
            int generation = ++_integrityGeneration;
            Thread worker = new Thread(delegate()
            {
                bool anyError = false;
                try
                {
                    ManagerOptions options = _manager.Options;
                    string cacheDir = ManifestCacheDir();
                    foreach (Srv region in new Srv[] { Srv.China, Srv.Global })
                    {
                        OfficialIndex index = null;
                        string regionError = null;
                        try { index = LoadOfficialIndex(region, options); }
                        catch (Exception ex) { regionError = ex.Message; }
                        if (index == null)
                        {
                            anyError = true;
                            _manager.Log("UI integrity check failed " + Regions.Key(region) + ": " + regionError);
                            foreach (string tier in ResourceIntegrityChecker.Tiers)
                                PostIntegrityTier(generation, region, FailedTierReport(tier, regionError));
                            continue;
                        }
                        string clientDir = ResourcePackPlanner.ResolveClientDir(options, region);
                        foreach (string tier in ResourceIntegrityChecker.Tiers)
                        {
                            TierIntegrity report;
                            try
                            {
                                report = ResourceIntegrityChecker.CheckTier(index, region, tier, clientDir, false,
                                    ManifestFetchFor(index, tier, cacheDir));
                            }
                            catch (Exception ex) { report = FailedTierReport(tier, ex.Message); }
                            if (!report.Checked)
                            {
                                anyError = true;
                                _manager.Log("UI integrity check failed " + Regions.Key(region) + ":" + tier + ": " + report.Error);
                            }
                            PostIntegrityTier(generation, region, report);
                        }
                    }
                }
                catch (Exception ex)
                {
                    anyError = true;
                    _manager.Log("UI integrity check crashed: " + ex);
                }
                try { BeginInvoke(new Action(delegate { OnIntegrityCheckFinished(generation, anyError); })); }
                catch { }
            });
            worker.IsBackground = true;
            worker.Start();
        }

        private void PostIntegrityTier(int generation, Srv region, TierIntegrity report)
        {
            try
            {
                BeginInvoke(new Action(delegate { OnIntegrityTierChecked(generation, region, report); }));
            }
            catch { }
        }

        // Local files may have changed (cleanup, download, update, settings), so any
        // in-flight check from before the change must be discarded and the persisted
        // "verified" flag must no longer be trusted.
        private void InvalidateIntegrity()
        {
            _integrityVerifiedUtc = DateTime.MinValue;
            ResourceIntegrityFlagStore.Delete(_manager.Options.AppRoot);
            _integrityGeneration++;
            if (_integrityBusy) _integrityRestart = true;
        }

        private Dictionary<string, string> BuildIntegrityFingerprints()
        {
            Dictionary<string, string> map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            ManagerOptions options = _manager.Options;
            ManagerStatus status = _status;
            foreach (Region region in Regions.All)
            {
                string version = "";
                if (status != null)
                {
                    RegionSnapshotInfo info = status.Regions.FirstOrDefault(x => x.Region == region);
                    if (info != null && info.GameVersion != null) version = info.GameVersion;
                }
                map[Regions.Key(region)] = ResourceIntegrityFlagStore.Fingerprint(options, region, version);
            }
            return map;
        }

        // Reuses the persisted result of the last successful pass when nothing changed,
        // so starting the tool does not rescan every tier again.
        private bool TryApplyIntegrityFlag()
        {
            IntegrityFlagSnapshot flag = ResourceIntegrityFlagStore.Load(_manager.Options.AppRoot);
            if (flag == null) return false;
            Dictionary<string, string> current = BuildIntegrityFingerprints();
            if (current.Count != flag.Fingerprints.Count) return false;
            foreach (KeyValuePair<string, string> pair in current)
            {
                string saved;
                if (!flag.Fingerprints.TryGetValue(pair.Key, out saved) ||
                    !String.Equals(saved, pair.Value, StringComparison.OrdinalIgnoreCase)) return false;
            }
            foreach (Region region in Regions.All)
                foreach (string tier in ResourceIntegrityChecker.Tiers)
                {
                    TierIntegrity report;
                    if (!flag.Reports.TryGetValue(ResourceIntegrityChecker.Key(region, tier), out report) ||
                        report == null || !report.Checked) return false;
                }
            foreach (KeyValuePair<string, TierIntegrity> pair in flag.Reports) _integrity[pair.Key] = pair.Value;
            _integrityVerifiedUtc = DateTime.UtcNow;
            _lastIntegrityUtc = DateTime.UtcNow;
            _manager.Log("UI integrity flag reused; savedAt=" + flag.VerifiedUtc.ToString("o"));
            return true;
        }

        // Each tier is published as soon as its own manifest check finishes, so one slow
        // region or tier never leaves the whole card stuck at "校验中".
        private void OnIntegrityTierChecked(int generation, Srv region, TierIntegrity report)
        {
            if (IsDisposed || generation != _integrityGeneration) return;
            _integrity[ResourceIntegrityChecker.Key(region, report.Tier)] = report;
            Invalidate();
        }

        private void OnIntegrityCheckFinished(int generation, bool anyError)
        {
            _integrityBusy = false;
            if (IsDisposed) return;
            if (generation != _integrityGeneration)
            {
                if (_integrityRestart)
                {
                    _integrityRestart = false;
                    StartIntegrityCheck();
                }
                return;
            }
            if (_integrityRestart)
            {
                _integrityRestart = false;
                StartIntegrityCheck();
                return;
            }
            // Guarantee every slot leaves "校验中" once a pass has finished, even if the
            // worker was interrupted or a region could not be resolved.
            int completeTiers = 0;
            foreach (Srv region in Regions.All)
                foreach (string tier in ResourceIntegrityChecker.Tiers)
                {
                    string key = ResourceIntegrityChecker.Key(region, tier);
                    TierIntegrity value;
                    if (!_integrity.TryGetValue(key, out value))
                    {
                        value = FailedTierReport(tier, anyError ? "校验失败" : "校验未完成");
                        _integrity[key] = value;
                    }
                    if (value.Checked && value.Complete) completeTiers++;
                }
            _manager.Log("UI integrity check complete; completeTiers=" + completeTiers + "/" +
                (Regions.All.Length * ResourceIntegrityChecker.Tiers.Length) + (anyError ? " (with errors)" : ""));
            _integrityVerifiedUtc = anyError ? DateTime.MinValue : DateTime.UtcNow;
            if (anyError)
                ResourceIntegrityFlagStore.Delete(_manager.Options.AppRoot);
            else
                ResourceIntegrityFlagStore.Save(_manager.Options.AppRoot, _integrity,
                    _integrityCheckFingerprints ?? BuildIntegrityFingerprints(), _integrityVerifiedUtc);
            Invalidate();
        }

        private bool HasFreshIntegrity(Srv region, string tier)
        {
            return ResourceIntegrityChecker.IsFreshForLaunch(IntegrityFor(region, tier), _integrityVerifiedUtc, DateTime.UtcNow);
        }

        private TierIntegrity IntegrityFor(Srv region, string tier)
        {
            TierIntegrity report;
            return _integrity.TryGetValue(ResourceIntegrityChecker.Key(region, tier), out report) ? report : null;
        }

        private TierIntegrity VerifyTierForLaunch(Srv region, string tier)
        {
            try
            {
                ManagerOptions options = _manager.Options;
                OfficialIndex index = LoadOfficialIndex(region, options);
                string clientDir = ResourcePackPlanner.ResolveClientDir(options, region);
                TierIntegrity report = ResourceIntegrityChecker.CheckTier(index, region, tier, clientDir, false,
                    ManifestFetchFor(index, tier, ManifestCacheDir()));
                if (report.Checked)
                {
                    _integrity[ResourceIntegrityChecker.Key(region, tier)] = report;
                    // A fresh on-demand result supersedes the persisted snapshot.
                    ResourceIntegrityFlagStore.Delete(_manager.Options.AppRoot);
                }
                return report;
            }
            catch (Exception ex)
            {
                _manager.Log("UI launch integrity check unavailable: " + ex.Message);
                return null;
            }
        }

        private bool ConfirmTierIntegrity(Srv region, string tier)
        {
            TierIntegrity cached = IntegrityFor(region, tier);
            TierIntegrity report = ResourceIntegrityChecker.IsFreshForLaunch(cached, _integrityVerifiedUtc, DateTime.UtcNow)
                ? cached
                : (VerifyTierForLaunch(region, tier) ?? cached);
            if (report != null && report.Checked && !report.Complete)
            {
                ShowInfo("资源不完整，已拒绝启动游戏",
                    Regions.DisplayName(region) + " 的 " + tier.ToUpperInvariant() + " 资源未通过官方清单校验：" + report.Summary +
                    "，待补 " + ResourcePackDownloader.FormatBytes(report.MissingBytes) + "。\n\n" +
                    "已阻止以 -krqlv=" + tier + " 启动。请点击卡片上该档位按钮补全下载，或改选校验完整的档位。",
                    MessageBoxIcon.Warning);
                return false;
            }
            return true;
        }

        private void UpdateBusy(string text, string detail)
        {
            try
            {
                BeginInvoke(new Action(delegate()
                {
                    if (!_busy) return;
                    _busyText = text;
                    _busyDetail = detail;
                    Invalidate();
                }));
            }
            catch { }
        }

        private static string FormatSpeed(double bytesPerSecond)
        {
            if (bytesPerSecond < 1) return "测速中";
            return ResourcePackDownloader.FormatSpeed(bytesPerSecond);
        }

        private void DownloadTierWorker(Srv region, string tier)
        {
            string upper = tier.ToUpperInvariant();
            try
            {
                ManagerOptions options = _manager.Options;
                string clientDir = ResourcePackPlanner.ResolveClientDir(options, region);
                string appId = ResourcePackPlanner.LocalAppId(clientDir);
                if (String.IsNullOrEmpty(appId)) appId = region == Srv.China ? "10003" : "50004";
                OfficialChannel channel = OfficialChannelReader.Read(options.LauncherDir(region), appId);
                OfficialIndex index = ResourcePackPlanner.FetchIndex(channel);
                bool allowUntested = region == Srv.Global && tier != "hd";
                ResourcePlan plan = ResourcePackPlanner.BuildInstallPlan(index, region, tier, clientDir, false, allowUntested, null);
                if (plan.Items.Count == 0)
                {
                    BeginInvoke(new Action(delegate()
                    {
                        ClearBusy();
                        RefreshStatus(false);
                        ShowNotice(upper + " 资源已完整，无需下载。");
                    }));
                    return;
                }
                string summary = "共 " + plan.Items.Count + " 项 / " + ResourcePackDownloader.FormatBytes(plan.TotalBytes) +
                    "，目标 " + plan.RootDir;
                UpdateBusy("正在下载 " + upper + " 资源…", "准备下载 · " + summary);
                Stopwatch clock = Stopwatch.StartNew();
                string title = "正在下载 " + upper + " 资源…";
                long displayBytes = 0;
                double speed = 0;              // bytes per second, exponentially smoothed
                long sampleBytes = 0;
                double sampleSeconds = 0;
                double lastPaint = -1;
                Action refresh = delegate()
                {
                    UpdateBusy(title, "已下载 " + ResourcePackDownloader.FormatBytes(displayBytes) +
                        " / " + ResourcePackDownloader.FormatBytes(plan.TotalBytes) +
                        " · " + FormatSpeed(speed) +
                        " · 共 " + plan.Items.Count + " 项 · 目标 " + plan.RootDir);
                };
                ResourceDownloadResult result = ResourcePackDownloader.Execute(plan, false,
                    delegate(string line)
                    {
                        int open = line.IndexOf('[');
                        int slash = open < 0 ? -1 : line.IndexOf('/', open + 1);
                        int close = slash < 0 ? -1 : line.IndexOf(']', slash + 1);
                        int current, total;
                        if (open >= 0 && slash > open && close > slash &&
                            Int32.TryParse(line.Substring(open + 1, slash - open - 1), out current) &&
                            Int32.TryParse(line.Substring(slash + 1, close - slash - 1), out total))
                        {
                            title = "正在下载 " + upper + " 资源 " + current + "/" + total + "…";
                            refresh();
                        }
                    },
                    delegate(long doneBytes, long planBytes, int doneItems, int totalItems)
                    {
                        displayBytes = doneBytes;
                        double now = clock.Elapsed.TotalSeconds;
                        double dt = now - sampleSeconds;
                        if (sampleSeconds == 0)
                        {
                            // First sample may already include a resumed .temp file; only
                            // set the baseline so throughput is not inflated by old bytes.
                            sampleBytes = doneBytes;
                            sampleSeconds = now;
                        }
                        else if (dt >= 0.12)
                        {
                            double instant = (doneBytes - sampleBytes) / dt;
                            if (instant < 0) instant = 0;
                            speed = speed <= 0 ? instant : speed * 0.55 + instant * 0.45;
                            sampleBytes = doneBytes;
                            sampleSeconds = now;
                        }
                        if (now - lastPaint >= 0.25 || doneBytes >= planBytes)
                        {
                            lastPaint = now;
                            refresh();
                        }
                    });
                BeginInvoke(new Action(delegate()
                {
                    ClearBusy();
                    RefreshStatus(false);
                    InvalidateIntegrity();
                    StartIntegrityCheck();
                    if (result.Failed == 0)
                    {
                        _launchTierPreferences[region] = tier;
                        SaveLaunchTierPreferences();
                        _manager.Log("UI TIER download " + Regions.Key(region) + " tier=" + tier +
                            " downloaded=" + result.Downloaded + " bytes=" + result.Bytes);
                        if (region == _selected) RefreshSelectionDependentChecks();
                        ShowNotice(upper + " 资源下载完成（" + result.Downloaded + " 项 / " +
                            ResourcePackDownloader.FormatBytes(result.Bytes) + "），已切换" +
                            Regions.DisplayName(region) + "启动档位为 " + upper + "。");
                    }
                    else
                    {
                        ShowInfo(upper + " 资源部分下载失败",
                            "成功 " + result.Downloaded + " 项，失败 " + result.Failed + " 项。\n" +
                            String.Join("\n", result.Errors.Take(6).ToArray()) +
                            "\n\n可再次点击 " + upper + " 按钮续传（已下载的文件会自动跳过）。", MessageBoxIcon.Warning);
                    }
                    Invalidate();
                }));
            }
            catch (Exception ex)
            {
                BeginInvoke(new Action(delegate()
                {
                    ClearBusy();
                    _manager.Log("UI TIER download error " + Regions.Key(region) + " " + tier + ": " + ex);
                    RefreshStatus(false);
                    InvalidateIntegrity();
                    StartIntegrityCheck();
                    ShowInfo(upper + " 资源下载未完成", ex.Message + "\n\n详细信息已写入管理日志。", MessageBoxIcon.Warning);
                }));
            }
        }

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                cp.ClassStyle |= 0x20000; // CS_DROPSHADOW
                return cp;
            }
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            using (GraphicsPath path = Draw.RoundRect(0f, 0f, ClientSize.Width, ClientSize.Height, 26f * _scale))
                this.Region = new System.Drawing.Region(path);
            _lastFrame = _clock.Elapsed.TotalSeconds;
            ShowResidentTray();
            StartHomeAccountRefresh();
            if (!TryApplyIntegrityFlag()) StartIntegrityCheck();
        }

        /// <summary>Creates the tray icon at startup so it stays resident for the whole session.</summary>
        private void ShowResidentTray()
        {
            if (_backgroundDock == null || _backgroundDock.IsDisposed)
                _backgroundDock = new BackgroundDock(this);
            _backgroundDock.ShowDock();
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            _bgStop = true;
            _timer.Stop();
            _timer.Dispose();
            if (_bgAnim != null)
            {
                _bgAnim.Dispose();
                _bgAnim = null;
            }
            if (_predownloadForm != null)
            {
                PredownloadForm form = _predownloadForm;
                _predownloadForm = null;
                try
                {
                    form.CloseWithoutPrompt();
                    form.Dispose();
                }
                catch { }
            }
            if (_backgroundDock != null)
            {
                BackgroundDock dock = _backgroundDock;
                _backgroundDock = null;
                dock.Dispose();
            }
            if (_windowIcon != null) _windowIcon.Dispose();
            if (_appIcon != null) _appIcon.Dispose();
            if (_iconEnergy != null) _iconEnergy.Dispose();
            if (_iconLiveness != null) _iconLiveness.Dispose();
            if (_iconStore != null) _iconStore.Dispose();
            if (_iconPass != null) _iconPass.Dispose();
            base.OnFormClosed(e);
        }

        private PointF DesignPoint(Point p)
        {
            return new PointF(p.X / _scale, p.Y / _scale);
        }

        private static Color AccentA(Srv region)
        {
            return region == Srv.China ? Palette.CnA : Palette.GlA;
        }

        private static Color AccentB(Srv region)
        {
            return region == Srv.China ? Palette.CnB : Palette.GlB;
        }

        private static int IndexOf(Srv region)
        {
            return region == Srv.China ? 0 : 1;
        }

        private static Srv RegionAt(int index)
        {
            return index == 0 ? Srv.China : Srv.Global;
        }

        private void RefreshStatus(bool deep)
        {
            try
            {
                ManagerStatus old = _status;
                ManagerStatus fresh = _manager.Inspect(deep);
                if (!deep && old != null)
                {
                    foreach (RegionSnapshotInfo info in fresh.Regions)
                    {
                        RegionSnapshotInfo previous = old.Regions.FirstOrDefault(x => x.Region == info.Region);
                        if (previous != null)
                        {
                            info.GameBytes = previous.GameBytes;
                            info.GameFiles = previous.GameFiles;
                        }
                    }
                }
                _status = fresh;
                if (deep) _lastDeep = _clock.Elapsed.TotalSeconds;
                if (!_selectionInitialized)
                {
                    _selectionInitialized = true;
                    if (!String.IsNullOrEmpty(_status.ActiveKey))
                    {
                        _selected = Regions.Parse(_status.ActiveKey);
                        _autoFollowActive = true;
                    }
                    else
                    {
                        _selected = GuessInitialRegion();
                        _autoFollowActive = true;
                    }
                }
                else if (_autoFollowActive && !String.IsNullOrEmpty(_status.ActiveKey))
                {
                    _selected = Regions.Parse(_status.ActiveKey);
                }
            }
            catch (Exception ex)
            {
                _manager.Log("UI inspect error: " + ex);
            }
        }

        private Srv GuessInitialRegion()
        {
            if (_status == null) return Srv.Global;
            Srv best = Srv.Global;
            DateTime newest = DateTime.MinValue;
            foreach (RegionSnapshotInfo info in _status.Regions)
            {
                string root = info.MetadataPath;
                if (String.IsNullOrEmpty(root)) continue;
                string log = Path.Combine(root, "Client", "Saved", "Logs", "Client.log");
                try
                {
                    if (File.Exists(log))
                    {
                        DateTime stamp = File.GetLastWriteTimeUtc(log);
                        if (stamp > newest)
                        {
                            newest = stamp;
                            best = info.Region;
                        }
                    }
                }
                catch { }
            }
            return best;
        }

        private static string HomeAccountKey(LauncherAccountSession session) { return session.AppId + "|" + session.PlayerId; }
        private static string HomeAccountKey(LiveAccountSnapshot snapshot) { return snapshot.AppId + "|" + snapshot.PlayerId; }

        private void SeedHomeAccountCache()
        {
            try
            {
                _accountSessions = AccountSessionReader.ReadCandidates();
                foreach (LauncherAccountSession session in _accountSessions)
                {
                    if (session.CachedSnapshot == null) continue;
                    string key = HomeAccountKey(session);
                    if (_accountSnapshots.ContainsKey(key)) continue;
                    LiveAccountSnapshot cached = new LiveAccountSnapshot();
                    cached.Data = session.CachedSnapshot;
                    cached.AppId = session.AppId;
                    cached.PlayerId = session.PlayerId;
                    cached.Region = session.Region;
                    cached.IsLive = false;
                    cached.SnapshotAt = DateTimeOffset.FromUnixTimeMilliseconds(session.CachedSnapshot.AsOfUnixMs).ToLocalTime();
                    cached.RefreshedAt = cached.SnapshotAt.Value;
                    cached.Note = "官方启动器缓存快照";
                    _accountSnapshots[key] = cached;
                }
            }
            catch { }
        }

        private LauncherAccountSession HomeSessionForSelected()
        {
            string appId = _selected == Srv.China ? "10003" : "50004";
            return _accountSessions.FirstOrDefault(s => s.AppId == appId);
        }

        private LiveAccountSnapshot HomeSnapshotForSelected()
        {
            LauncherAccountSession session = HomeSessionForSelected();
            if (session == null) return null;
            LiveAccountSnapshot snapshot;
            return _accountSnapshots.TryGetValue(HomeAccountKey(session), out snapshot) ? snapshot : null;
        }

        private void StartHomeAccountRefresh()
        {
            if (_accountBusy || IsDisposed) return;
            _accountBusy = true;
            _accountLastAttemptUtc = DateTime.UtcNow;
            Thread worker = new Thread(delegate()
            {
                List<LauncherAccountSession> fresh = new List<LauncherAccountSession>();
                List<LiveAccountSnapshot> lives = new List<LiveAccountSnapshot>();
                Dictionary<string, string> errors = new Dictionary<string, string>();
                string generalError = null;
                try
                {
                    fresh = AccountSessionReader.ReadCandidates();
                    foreach (LauncherAccountSession session in fresh)
                    {
                        try { lives.Add(AccountLiveClient.Refresh(session)); }
                        catch (Exception ex) { errors[HomeAccountKey(session)] = ex.Message; }
                    }
                }
                catch (Exception ex) { generalError = ex.Message; }
                if (IsDisposed || !IsHandleCreated) return;
                try { BeginInvoke(new Action(delegate { OnHomeAccountRefresh(fresh, lives, errors, generalError); })); }
                catch { }
            });
            worker.IsBackground = true;
            worker.Start();
        }

        private void OnHomeAccountRefresh(List<LauncherAccountSession> fresh, List<LiveAccountSnapshot> lives, Dictionary<string, string> errors, string generalError)
        {
            _accountBusy = false;
            _accountLastSuccessUtc = DateTime.UtcNow;
            if (fresh.Count > 0)
            {
                _accountSessions = fresh;
                SeedHomeAccountCache();
            }
            foreach (LiveAccountSnapshot live in lives)
            {
                string key = HomeAccountKey(live);
                _accountSnapshots[key] = live;
                _accountErrors.Remove(key);
                AccountGameData d = live.Data;
                _manager.Log("ACCOUNT live refresh app=" + live.AppId + " uid=" + GachaRules.MaskUid(live.PlayerId) + " energy=" + d.Energy + "/" + d.MaxEnergy + " level=" + d.Level);
            }
            foreach (KeyValuePair<string, string> pair in errors) _accountErrors[pair.Key] = pair.Value;
            if (generalError != null) _accountErrors["*"] = generalError;
            Invalidate();
        }

        private void OnTimerTick(object sender, EventArgs e)
        {
            double now = _clock.Elapsed.TotalSeconds;
            float dt = (float)Math.Min(0.06, Math.Max(0.001, now - _lastFrame));
            _lastFrame = now;
            if (_notice.Length > 0 && now >= _noticeUntil)
            {
                _notice = "";
                Invalidate();
            }
            float ease = Math.Min(1f, dt * 11f);
            for (int i = 0; i < 2; i++)
            {
                _hoverAnim[i] += (((_hoverCard == i) ? 1f : 0f) - _hoverAnim[i]) * ease;
                _selectAnim[i] += (((IndexOf(_selected) == i) ? 1f : 0f) - _selectAnim[i]) * ease;
            }
            _buttonHoverAnim += ((_hoverButton && !_busy ? 1f : 0f) - _buttonHoverAnim) * Math.Min(1f, dt * 15f);
            _buttonPressAnim += ((_pressButton ? 1f : 0f) - _buttonPressAnim) * Math.Min(1f, dt * 24f);
            _predownloadHoverAnim += ((_hoverPredownload && _predownloadVisible && !_busy ? 1f : 0f) - _predownloadHoverAnim) * Math.Min(1f, dt * 15f);
            _predownloadPressAnim += ((_pressPredownload ? 1f : 0f) - _predownloadPressAnim) * Math.Min(1f, dt * 24f);
            _gachaHoverAnim += ((_hoverGacha && !_busy ? 1f : 0f) - _gachaHoverAnim) * Math.Min(1f, dt * 15f);
            _launcherHoverAnim += ((_hoverLauncher && !_busy ? 1f : 0f) - _launcherHoverAnim) * Math.Min(1f, dt * 15f);
            _accountHoverAnim += ((_hoverAccount && !_busy ? 1f : 0f) - _accountHoverAnim) * Math.Min(1f, dt * 15f);
            _accountRefreshHoverAnim += ((_hoverAccountRefresh ? 1f : 0f) - _accountRefreshHoverAnim) * Math.Min(1f, dt * 16f);
            _settingsHoverAnim += ((_hoverSettings && !_busy ? 1f : 0f) - _settingsHoverAnim) * Math.Min(1f, dt * 15f);
            _cleanupHoverAnim += ((_hoverCleanup && !_busy ? 1f : 0f) - _cleanupHoverAnim) * Math.Min(1f, dt * 15f);
            _pureHoverAnim += ((_hoverPure ? 1f : 0f) - _pureHoverAnim) * Math.Min(1f, dt * 15f);
            _closeHoverAnim += ((_hoverClose ? 1f : 0f) - _closeHoverAnim) * Math.Min(1f, dt * 16f);
            _minHoverAnim += ((_hoverMin ? 1f : 0f) - _minHoverAnim) * Math.Min(1f, dt * 16f);
            bool moving = Math.Abs(_buttonHoverAnim - (_hoverButton && !_busy ? 1f : 0f)) > 0.004f ||
                Math.Abs(_buttonPressAnim - (_pressButton ? 1f : 0f)) > 0.004f ||
                Math.Abs(_predownloadHoverAnim - (_hoverPredownload && _predownloadVisible && !_busy ? 1f : 0f)) > 0.004f ||
                Math.Abs(_predownloadPressAnim - (_pressPredownload ? 1f : 0f)) > 0.004f ||
                Math.Abs(_gachaHoverAnim - (_hoverGacha && !_busy ? 1f : 0f)) > 0.004f ||
                Math.Abs(_launcherHoverAnim - (_hoverLauncher && !_busy ? 1f : 0f)) > 0.004f ||
                Math.Abs(_accountHoverAnim - (_hoverAccount && !_busy ? 1f : 0f)) > 0.004f ||
                Math.Abs(_accountRefreshHoverAnim - (_hoverAccountRefresh ? 1f : 0f)) > 0.004f ||
                Math.Abs(_settingsHoverAnim - (_hoverSettings && !_busy ? 1f : 0f)) > 0.004f ||
                Math.Abs(_cleanupHoverAnim - (_hoverCleanup && !_busy ? 1f : 0f)) > 0.004f ||
                Math.Abs(_pureHoverAnim - (_hoverPure ? 1f : 0f)) > 0.004f ||
                Math.Abs(_closeHoverAnim - (_hoverClose ? 1f : 0f)) > 0.004f ||
                Math.Abs(_minHoverAnim - (_hoverMin ? 1f : 0f)) > 0.004f;
            for (int i = 0; i < _tierHoverAnim.Length; i++)
            {
                float tierTarget = _hoverTier == i && !_busy ? 1f : 0f;
                if (Math.Abs(_tierHoverAnim[i] - tierTarget) > 0.004f) moving = true;
                _tierHoverAnim[i] += (tierTarget - _tierHoverAnim[i]) * Math.Min(1f, dt * 16f);
            }
            for (int i = 0; i < 2; i++)
            {
                if (Math.Abs(_hoverAnim[i] - (_hoverCard == i ? 1f : 0f)) > 0.004f) moving = true;
                if (Math.Abs(_selectAnim[i] - (IndexOf(_selected) == i ? 1f : 0f)) > 0.004f) moving = true;
            }
            if (!_busy && now - _lastPoll > 0.72)
            {
                _lastPoll = now;
                bool deep = now - _lastDeep > 5.0;
                RefreshStatus(deep);
            }
            if (!_accountBusy && (DateTime.UtcNow - _accountLastAttemptUtc).TotalSeconds >= AccountAutoRefreshSeconds)
                StartHomeAccountRefresh();
            if (!_integrityBusy && (DateTime.UtcNow - _lastIntegrityUtc).TotalSeconds >= IntegrityRefreshSeconds)
            {
                if (!TryApplyIntegrityFlag()) StartIntegrityCheck();
            }
            if (!_updateCheckBusy && (DateTime.UtcNow - _lastUpdateCheckUtc).TotalSeconds >= UpdateCheckSeconds)
                StartUpdateCheck();
            if (!_redeemBusy && (DateTime.UtcNow - _lastRedeemFetchUtc).TotalSeconds >= RedeemRefreshSeconds)
                StartRedeemRefresh(false);
            if (_copiedRedeem >= 0 && DateTime.UtcNow >= _copiedRedeemUntilUtc)
            {
                _copiedRedeem = -1;
                Invalidate();
            }
            // Animate interactions smoothly, but do not keep a full GDI+ repaint running
            // continuously while the window is sitting idle or minimized.
            // Background animation repaints at ~20 fps; pause it while a synchronous action
            // is busy or any owned popup (predownload / cleanup / settings / dialogs) is visible,
            // so the heavy full-window repaint never starves the popup's own updates.
            bool animateBackground = _bgAnim != null && !_busy && !HasVisibleOwnedForm();
            if (WindowState != FormWindowState.Minimized &&
                (moving || (animateBackground && now - _lastPaint >= 0.05) || now - _lastPaint > 0.13))
            {
                _lastPaint = now;
                Invalidate();
            }
        }

        private bool HasVisibleOwnedForm()
        {
            Form[] owned = OwnedForms;
            for (int i = 0; i < owned.Length; i++)
                if (owned[i] != null && owned[i].Visible) return true;
            return false;
        }

        /// <summary>True once the official check finds the local bundle behind the live version.</summary>
        private bool NeedsGameUpdate()
        {
            return _updateCheckDone && !String.IsNullOrEmpty(_liveVersion) &&
                !String.Equals(_localVersion, _liveVersion, StringComparison.OrdinalIgnoreCase);
        }

        private Presentation BuildPresentation()
        {
            Presentation p = new Presentation();
            Color accentA = AccentA(_selected);
            Color accentB = AccentB(_selected);
            p.Accent = accentA;
            p.ButtonA = accentA;
            p.ButtonB = accentB;
            p.Enabled = true;
            p.UpdateEnabled = false;
            p.PredownloadEnabled = false;
            p.Pulse = false;
            if (_status == null)
            {
                p.Enabled = false;
                p.ButtonText = "正在读取状态…";
                p.StatusTitle = "正在读取状态";
                p.StatusDetail = "正在核对目录入口与官方启动器。";
                p.Accent = Palette.Muted;
                return p;
            }
            if (_busy)
            {
                p.Enabled = false;
                p.ButtonText = _busyText;
                p.StatusTitle = _busyText;
                p.StatusDetail = String.IsNullOrEmpty(_busyDetail) ? "请稍候，不要关闭工具或运行中的程序。" : _busyDetail;
                p.Accent = Palette.Amber;
                p.Pulse = true;
                return p;
            }
            if (!_status.IsReady)
            {
                p.Enabled = _status.CanMigrate && !_status.GameRunning && !_status.UpdaterRunning && !_status.LauncherRunning;
                p.ButtonText = _status.LauncherRunning ? "请先退出官方启动器" :
                    (_status.CanMigrate ? "整理目录并启用切换  →" : "目录需要检查");
                p.StatusTitle = _status.Heading;
                p.StatusDetail = _status.LauncherRunning
                    ? "请从任务栏或系统托盘完全退出官方启动器后再整理；工具不会强制结束官方进程。"
                    : _status.Detail;
                p.Accent = Palette.Amber;
                p.ButtonA = Color.FromArgb(255, 197, 116);
                p.ButtonB = Color.FromArgb(246, 161, 102);
                p.Pulse = true;
                return p;
            }
            string activeName = Regions.DisplayName(Regions.Parse(_status.ActiveKey));
            string selectedName = Regions.DisplayName(_selected);
            string tier = GetLaunchTier(_selected);
            if (_status.GameRunning)
            {
                p.Enabled = true;
                p.KillMode = true;
                // Predownload only writes launcherDownload caches; it is safe while the game runs.
                p.PredownloadEnabled = true;
                p.ButtonText = "关闭游戏";
                p.StatusTitle = activeName + "游戏正在运行";
                p.StatusDetail = "可结束游戏及其子进程；不会关闭官方启动器。未保存的游戏进度可能丢失。";
                p.Accent = Palette.Danger;
                p.ButtonA = Color.FromArgb(255, 129, 112);
                p.ButtonB = Color.FromArgb(231, 76, 104);
                p.Pulse = false;
                return p;
            }
            if (_status.UpdaterRunning)
            {
                p.Enabled = false;
                p.ButtonText = "官方启动器正在更新";
                p.StatusTitle = "检测到更新程序正在运行";
                p.StatusDetail = "请等待官方更新或校验完成，工具不会中断官方进程。";
                p.Accent = Palette.Amber;
                p.ButtonA = Palette.Amber;
                p.ButtonB = Palette.Amber;
                p.Pulse = true;
                return p;
            }
            bool selectedIsActive = String.Equals(_status.ActiveKey, Regions.Key(_selected), StringComparison.OrdinalIgnoreCase);
            if (selectedIsActive)
            {
                if (_status.LauncherRunning)
                {
                    p.Enabled = false;
                    p.ButtonText = "请先退出官方启动器";
                    p.StatusTitle = "官方启动器正在运行";
                    p.StatusDetail = "请先关闭官方启动器，再从这里直接启动游戏，避免官方校验与游戏同时访问文件。";
                    p.Accent = Palette.Amber;
                }
                else
                {
                    p.Enabled = true;
                    p.UpdateEnabled = true;
                    p.PredownloadEnabled = true;
                    p.UpdateMode = NeedsGameUpdate();
                    p.ButtonText = p.UpdateMode ? "更新到 " + _liveVersion + "  →"
                        : "启动" + selectedName + "游戏  →";
                    p.StatusTitle = p.UpdateMode ? "本地版本与官方不符 · 点击即更新"
                        : "一切就绪 · 当前为" + activeName;
                    p.StatusDetail = p.UpdateMode
                        ? "本地 " + (String.IsNullOrEmpty(_localVersion) ? "未登记" : _localVersion) +
                          "，官方正式版 " + _liveVersion + "；已有预下载内容直接用本地缓存更新，否则拉取官方资源包。"
                        : "直接运行 Client-Win64-Shipping.exe -krqlv=" + tier + "；资源下载与版本更新全部由本软件完成。";
                }
                return p;
            }
            p.Enabled = !_status.LauncherRunning;
            p.UpdateMode = NeedsGameUpdate();
            p.ButtonText = p.UpdateMode ? "更新到 " + _liveVersion + "  →"
                : "切换并启动" + selectedName + "游戏  →";
            if (_status.LauncherRunning)
            {
                p.ButtonText = "请先退出官方启动器";
                p.StatusTitle = "切换前请先退出官方启动器";
                p.StatusDetail = "请从任务栏或系统托盘完全退出官方启动器；工具不会强制结束正在运行或更新的官方进程。";
                p.Accent = Palette.Amber;
            }
            else
            {
                p.UpdateEnabled = true;
                p.PredownloadEnabled = true;
                p.StatusTitle = p.UpdateMode ? "所选服务器版本落后 · 先更新再启动"
                    : "准备从" + activeName + "切换到" + selectedName;
                p.StatusDetail = p.UpdateMode
                    ? "本地与官方正式版 " + _liveVersion + " 不符；点主按钮即更新，完成后再切换启动。"
                    : "启动时自动切换唯一活动入口，再以 -krqlv=" + tier + " 直接运行" + selectedName + "客户端；另一版本保持不变。";
            }
            p.Accent = accentA;
            return p;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            Graphics g = e.Graphics;
            g.ScaleTransform(_scale, _scale);
            RenderScene(g, _clock.Elapsed.TotalSeconds);
        }


        /// <summary>Loads the cached official background (if already auto-updated) or the built-in pack; falls back to procedural glows if absent.</summary>
        private BackgroundAnimation EnsureBackgroundAnimation()
        {
            if (!_bgAnimTried)
            {
                _bgAnimTried = true;
                try
                {
                    string cached = BackgroundAutoUpdater.PackPath(_manager.Options);
                    if (File.Exists(cached)) _bgAnim = BackgroundAnimation.TryLoadFile(cached);
                }
                catch { _bgAnim = null; }
                if (_bgAnim == null)
                {
                    try { _bgAnim = BackgroundAnimation.TryLoad(Assembly.GetExecutingAssembly(), "WuWaSwitch.bg.frames"); }
                    catch { _bgAnim = null; }
                }
            }
            return _bgAnim;
        }

        /// <summary>Follows the official background feed in the background so new versions switch automatically.</summary>
        private void QueueBackgroundRefresh(OfficialIndex index)
        {
            if (index == null || String.IsNullOrEmpty(index.BackgroundFunctionCode) ||
                String.IsNullOrEmpty(index.ConfigUrl) || _bgStop) return;
            lock (_bgSync)
            {
                _bgPendingIndex = index;
                if (_bgWorkerRunning) return;
                _bgWorkerRunning = true;
            }
            Thread worker = new Thread(delegate()
            {
                while (true)
                {
                    OfficialIndex pending;
                    lock (_bgSync)
                    {
                        pending = _bgPendingIndex;
                        _bgPendingIndex = null;
                        if (pending == null || _bgStop) { _bgWorkerRunning = false; return; }
                    }
                    try
                    {
                        BackgroundUpdateResult result = BackgroundAutoUpdater.Refresh(_manager.Options, pending,
                            delegate(string message) { _manager.Log("BG " + message); });
                        if (result == null || !result.Changed) continue;
                        BackgroundAnimation next = null;
                        try
                        {
                            if (String.Equals(result.Source, "cache", StringComparison.OrdinalIgnoreCase))
                                next = BackgroundAnimation.TryLoadFile(BackgroundAutoUpdater.PackPath(_manager.Options));
                            if (next == null)
                                next = BackgroundAnimation.TryLoad(Assembly.GetExecutingAssembly(), "WuWaSwitch.bg.frames");
                        }
                        catch { next = null; }
                        if (next != null)
                        {
                            try { BeginInvoke(new Action(delegate() { ApplyBackgroundAnimation(next); })); }
                            catch { next.Dispose(); }
                        }
                    }
                    catch (Exception ex)
                    {
                        try { _manager.Log("BG refresh failed: " + ex.Message); } catch { }
                    }
                }
            });
            worker.IsBackground = true;
            worker.Name = "WuWaSwitch.BackgroundRefresh";
            worker.Start();
        }

        private void ApplyBackgroundAnimation(BackgroundAnimation next)
        {
            if (next == null) return;
            if (IsDisposed || !IsHandleCreated) { next.Dispose(); return; }
            BackgroundAnimation old = _bgAnim;
            _bgAnim = next;
            _bgAnimTried = true;
            if (old != null && !ReferenceEquals(old, next))
            {
                try { old.Dispose(); } catch { }
            }
            Invalidate();
        }

        /// <summary>Procedural fallback backdrop (used only if the official animated background resource is missing).</summary>
        private void DrawAnimatedBackdrop(Graphics g, double now)
        {
            for (int i = 0; i < 3; i++)
            {
                double phase = now * (0.045 + i * 0.012) + i * 2.1;
                float cx = (float)(BaseW * (0.5 + 0.42 * Math.Sin(phase)));
                float cy = (float)(BaseH * (0.34 + 0.20 * Math.Cos(phase * 0.73 + i)));
                float radius = 280f + 80f * (float)Math.Sin(phase * 0.6 + i);
                Color tint = i == 0 ? Palette.CnA : (i == 1 ? Palette.GlA : Color.FromArgb(92, 106, 224));
                int alpha = 9 + (int)(8 * (0.5 + 0.5 * Math.Sin(phase)));
                Draw.FillGlow(g, cx, cy, radius, tint, alpha);
            }
            float sweepX = (float)((now * 24.0) % (BaseW + 520.0)) - 260f;
            RectangleF band = new RectangleF(sweepX - 170f, 0f, 340f, BaseH);
            using (LinearGradientBrush sweep = new LinearGradientBrush(band,
                Color.FromArgb(0, 120, 190, 255), Color.FromArgb(13, 120, 190, 255), 0f))
            {
                sweep.SetSigmaBellShape(0.5f);
                g.FillRectangle(sweep, band);
            }
        }

        /// <summary>Startup/periodic check of the official index.json; versions are never hardcoded.</summary>
        /// <summary>Selection or launch tier changed: discard the previous region's status and re-check immediately.</summary>
        private void RefreshSelectionDependentChecks()
        {
            _updateCheckDone = false;
            _updateHint = "正在核对官方版本…";
            _updateBadge = false;
            _predownloadVisible = false;
            _predownloadComplete = false;
            _hoverPredownload = false;
            _pressPredownload = false;
            _updateCheckBusy = false;
            StartUpdateCheck();
            Invalidate();
        }

        private void StartUpdateCheck()
        {
            // A newer check supersedes any older in-flight one (e.g. the user switched servers
            // while the previous region's request was still running).
            _updateCheckBusy = true;
            _lastUpdateCheckUtc = DateTime.UtcNow;
            int seq = ++_updateCheckSeq;
            Srv region = _selected;
            string tier = GetVersionTier(region);
            bool lastVisible = _predownloadVisible;
            Thread worker = new Thread(delegate()
            {
                string hint = "正在核对官方版本…";
                bool badge = false;
                bool visible = lastVisible; // keep the last known state when the official channel is unreachable
                bool needUpdate = false;
                bool success = false;
                bool preComplete = false;
                string local = "", live = "";
                try
                {
                    string clientDir = ResourcePackPlanner.ResolveClientDir(_manager.Options, region);
                    string appId = ResourcePackPlanner.LocalAppId(clientDir);
                    if (String.IsNullOrEmpty(appId)) appId = region == Srv.China ? "10003" : "50004";
                    OfficialChannel channel = OfficialChannelReader.Read(_manager.Options.LauncherDir(region), appId);
                    OfficialIndex index = ResourcePackPlanner.FetchIndex(channel);
                    QueueBackgroundRefresh(index);
                    PackInfo pre = null;
                    index.PredownloadPacks.TryGetValue(tier, out pre);
                    PackInfo livePack = index.Pack(tier);
                    local = ResourcePackPlanner.LocalBundleVersion(clientDir, tier) ?? "";
                    live = livePack == null ? "" : livePack.Version;
                    needUpdate = !String.IsNullOrEmpty(live) &&
                        !String.Equals(local, live, StringComparison.OrdinalIgnoreCase);
                    // The predownload button only exists during the official window.
                    visible = index.HasPredownload && pre != null && !String.IsNullOrEmpty(live) &&
                        !String.Equals(live, pre.Version, StringComparison.OrdinalIgnoreCase);
                    // Green tick when every required pack has a complete-cache marker.
                    if (visible)
                    {
                        List<string> packs = IncrementalApplyPlanner.BundlePacks(clientDir, tier);
                        preComplete = packs.Count > 0;
                        foreach (string pack in packs)
                        {
                            PackInfo packInfo;
                            string packVersion = index.PredownloadPacks.TryGetValue(pack, out packInfo)
                                ? packInfo.Version : pre.Version;
                            string marker = Path.Combine(ResourcePackPlanner.OfficialPredownloadRoot(clientDir),
                                pack, packVersion, "wuwa-switch-complete.json");
                            if (!File.Exists(marker)) { preComplete = false; break; }
                        }
                    }
                    if (needUpdate)
                    {
                        hint = "本地 " + (String.IsNullOrEmpty(local) ? "未登记" : local) + " → 官方正式版 " + live +
                            "  ·  点主按钮「更新」直接升级";
                        badge = true;
                    }
                    else if (visible)
                    {
                        hint = "发现 " + pre.Version + " 预下载  ·  正式版 " + live + "  ·  点右侧「预下载」备资源";
                        badge = true;
                    }
                    else hint = "已是最新正式版本 " + live + "  ·  预下载入口已自动收起";
                    success = true;
                }
                catch (Exception ex)
                {
                    hint = "官方资源通道暂不可用：" + ex.Message;
                }
                string result = hint;
                bool showBadge = badge;
                bool showPredownload = visible;
                bool showComplete = preComplete;
                bool checkedOk = success;
                string resultLocal = local, resultLive = live;
                try
                {
                    BeginInvoke(new Action(delegate
                    {
                        if (seq != _updateCheckSeq) return; // stale result from a previous selection/tier
                        _updateHint = result;
                        _updateBadge = showBadge;
                        _predownloadVisible = showPredownload;
                        _predownloadComplete = showComplete;
                        if (!showPredownload) { _hoverPredownload = false; _pressPredownload = false; }
                        if (checkedOk)
                        {
                            _localVersion = resultLocal;
                            _liveVersion = resultLive;
                            _updateCheckDone = true;
                        }
                        _updateCheckBusy = false;
                        Invalidate();
                    }));
                }
                catch { if (seq == _updateCheckSeq) _updateCheckBusy = false; }
            });
            worker.IsBackground = true;
            worker.Start();
        }

        private void RenderScene(Graphics g, double now)
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            RectangleF full = new RectangleF(0f, 0f, BaseW, BaseH);
            BackgroundAnimation bgAnim = EnsureBackgroundAnimation();
            if (bgAnim != null)
            {
                bgAnim.Draw(g, full, now);
                // Pure mode shows the untouched full-resolution animation; normal mode dims it for card readability.
                if (!_cardsHidden)
                {
                    using (LinearGradientBrush scrim = new LinearGradientBrush(full,
                        Color.FromArgb(158, 9, 14, 30), Color.FromArgb(204, 6, 10, 22), 118f))
                        g.FillRectangle(scrim, full);
                }
            }
            else
            {
                using (LinearGradientBrush bg = new LinearGradientBrush(full, Palette.BgTop, Palette.BgBottom, 118f))
                    g.FillRectangle(bg, full);
            }

            if (_cardsHidden)
            {
                DrawHeader(g, now, BuildPresentation());
                return;
            }

            float cnEnergy = 0.30f + _selectAnim[0] * 0.32f + _hoverAnim[0] * 0.12f + (_hoverCard == 0 ? 0.06f : 0f);
            float glEnergy = 0.30f + _selectAnim[1] * 0.32f + _hoverAnim[1] * 0.12f + (_hoverCard == 1 ? 0.06f : 0f);
            Draw.FillGlow(g, 120f, 205f, 520f, Palette.CnA, (int)(42f * cnEnergy));
            Draw.FillGlow(g, 1045f, 230f, 550f, Palette.GlA, (int)(48f * glEnergy));
            Draw.FillGlow(g, 580f, 690f, 520f, Color.FromArgb(92, 106, 224), 19);
            if (bgAnim == null) DrawAnimatedBackdrop(g, now);

            foreach (Star star in _stars)
            {
                float twinkle = 0.68f + 0.32f * (float)Math.Sin(now * star.Speed + star.Phase);
                int alpha = (int)(star.Alpha * twinkle * 255f);
                if (alpha <= 0) continue;
                Color tint = star.Tint == 0 ? Color.FromArgb(255, 205, 170) :
                    (star.Tint == 1 ? Color.FromArgb(170, 225, 255) : Color.FromArgb(222, 232, 255));
                using (SolidBrush brush = new SolidBrush(Color.FromArgb(alpha, tint)))
                    g.FillEllipse(brush, star.X - star.Radius, star.Y - star.Radius, star.Radius * 2f, star.Radius * 2f);
            }

            Presentation p = BuildPresentation();
            if (_previewForceUpdateMode)
            {
                p.Enabled = true;
                p.UpdateEnabled = true;
                p.UpdateMode = true;
                p.KillMode = false;
                p.ButtonText = "更新到 4.0.0  →";
                p.StatusTitle = "本地版本与官方不符 · 点击即更新";
                p.StatusDetail = "本地 3.8.0，官方正式版 4.0.0；已有预下载内容直接用本地缓存更新，否则拉取官方资源包。";
                p.Accent = Palette.Amber;
            }
            DrawHeader(g, now, p);
            DrawHomeAccountStrip(g, now);
            Draw.Text(g, "选择要启动的服务器", Fonts.Section, Palette.Text, 44f, 216f);
            Draw.TextRight(g, "点击卡片选择  ·  启动时自动切换当前目录入口", Fonts.Hint, Palette.Muted, BaseW - 44f, 225f);

            DrawCard(g, Srv.China, _cnRect, now);
            DrawCard(g, Srv.Global, _glRect, now);
            DrawStatusPanel(g, p, now);
            DrawPrimaryButton(g, p, now);
            DrawPredownloadButton(g, p, now);
            DrawLauncherButton(g);
            DrawFooter(g);

            using (GraphicsPath outline = Draw.RoundRect(0.8f, 0.8f, BaseW - 1.6f, BaseH - 1.6f, 25.5f))
            using (LinearGradientBrush outlineBrush = new LinearGradientBrush(full, Color.FromArgb(158, 77, 98, 148), Color.FromArgb(55, 35, 47, 76), 125f))
            using (Pen outlinePen = new Pen(outlineBrush, 1.2f))
                g.DrawPath(outlinePen, outline);
        }

        private void DrawHomeAccountStrip(Graphics g, double now)
        {
            RectangleF rect = _homeAccountRect;
            Color accentA = AccentA(_selected);
            Color accentB = AccentB(_selected);
            LiveAccountSnapshot snapshot = HomeSnapshotForSelected();
            LauncherAccountSession session = HomeSessionForSelected();
            string key = session == null ? "" : HomeAccountKey(session);
            string error;
            _accountErrors.TryGetValue(key, out error);
            using (GraphicsPath path = Draw.RoundRect(rect, 22f))
            {
                Color top = Palette.Mix(Color.FromArgb(23, 31, 51), accentA, snapshot != null ? 0.055f : 0.025f);
                Color bottom = Palette.Mix(Color.FromArgb(15, 23, 41), accentB, 0.04f);
                using (LinearGradientBrush fill = new LinearGradientBrush(rect, top, bottom, 95f)) g.FillPath(fill, path);
                GraphicsState state = g.Save();
                g.SetClip(path, CombineMode.Intersect);
                Draw.FillGlow(g, rect.X + 74f, rect.Y + 62f, 180f, accentA, snapshot != null ? 34 : 14);
                Draw.FillGlow(g, rect.Right - 295f, rect.Y + 118f, 220f, accentB, snapshot != null ? 17 : 7);
                g.Restore(state);
                using (LinearGradientBrush border = new LinearGradientBrush(rect, Palette.Alpha(accentA, snapshot != null ? 126 : 67), Color.FromArgb(38, 49, 75), 10f))
                using (Pen pen = new Pen(border, 1.15f)) g.DrawPath(pen, path);
            }
            float cy = rect.Y + 58f;
            if (snapshot == null)
            {
                using (SolidBrush dot = new SolidBrush(Palette.Alpha(accentA, 230))) g.FillEllipse(dot, rect.X + 25f, cy - 4f, 8f, 8f);
                Draw.Text(g, "实时账号 · " + Regions.DisplayName(_selected), Fonts.StatusTitle, Palette.Text, rect.X + 44f, rect.Y + 20f);
                string detail = session == null
                    ? "打开并登录" + Regions.DisplayName(_selected) + "官方启动器并进入首页，账号数据会自动显示在这里。"
                    : "正在读取官方启动器会话，请稍候…";
                if (!String.IsNullOrEmpty(error)) detail = "暂未取得实时数据：" + error + "  可在官方启动器首页加载后点右侧刷新。";
                Draw.Text(g, detail, Fonts.StatusDetail, Palette.TextSoft, rect.X + 44f, rect.Y + 50f);
                Draw.Text(g, _accountBusy ? "正在连接官方 SDK 接口…" : "自动刷新周期：每 5 分钟 · 仅只读本机官方启动器会话", Fonts.Indicator, Palette.Muted, rect.X + 44f, rect.Y + 73f);
                DrawHomeRefreshButton(g, accentA, now);
                return;
            }
            AccountGameData d = snapshot.Data;
            long nowMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            int energy = d.PredictedEnergy(nowMs);
            // Identity
            float cx = rect.X + 39f;
            using (GraphicsPath circle = new GraphicsPath())
            {
                circle.AddEllipse(cx - 25f, cy - 25f, 50f, 50f);
                using (LinearGradientBrush fill = new LinearGradientBrush(new RectangleF(cx - 25f, cy - 25f, 50f, 50f), Palette.Mix(accentA, Color.FromArgb(25, 36, 56), 0.42f), Color.FromArgb(20, 29, 48), 60f)) g.FillPath(fill, circle);
                using (Pen ring = new Pen(Palette.Alpha(accentA, 205), 1.6f)) g.DrawPath(ring, circle);
            }
            string initial = String.IsNullOrEmpty(d.Name) ? "?" : d.Name.Substring(0, 1).ToUpperInvariant();
            Draw.TextCenter(g, initial, Fonts.Brand, Color.White, new RectangleF(cx - 24f, cy - 23f, 48f, 47f));
            Draw.Text(g, d.Name, Fonts.Brand, Palette.Text, rect.X + 78f, rect.Y + 13f);
            string levelLine = "联觉等级 " + d.Level + "  ·  索拉等级 " + d.WorldLevel;
            Draw.Text(g, levelLine, Fonts.Locale, Palette.Mix(accentA, Color.White, 0.15f), rect.X + 79f, rect.Y + 50f);
            Draw.Text(g, "特征码 " + d.Id.ToString(CultureInfo.InvariantCulture), Fonts.StatusDetail, Palette.TextSoft, rect.X + 79f, rect.Y + 75f);
            // Vertical divider between identity and metrics.
            using (Pen sep = new Pen(Color.FromArgb(54, 91, 112, 144), 1f)) g.DrawLine(sep, rect.X + 286f, rect.Y + 21f, rect.X + 286f, rect.Bottom - 21f);
            float startX = rect.X + 302f;
            float colW = (rect.Width - 396f) / 4f;
            DrawHomeMetric(g, startX, rect.Y + 16f, _iconEnergy, "结晶波片", energy.ToString("N0"), "/ " + d.MaxEnergy.ToString("N0"),
                energy >= d.MaxEnergy ? "波片已回满" : (d.EnergyRecoverTime > nowMs ? FormatHomeDuration(d.EnergyRecoverTime - nowMs) + "后回满" : "每 6 分钟恢复 1 点"), accentA, 0);
            DrawHomeMetric(g, startX + colW, rect.Y + 16f, _iconStore, "结晶波频", d.StoreEnergy.ToString("N0"), "/ " + d.MaxStoreEnergy.ToString("N0"),
                "溢出波片存储", Color.FromArgb(129, 224, 137), 1);
            DrawHomeMetric(g, startX + colW * 2f, rect.Y + 16f, _iconLiveness, "活跃度", d.Liveness.ToString("N0"), "/ " + d.LivenessMaxCount.ToString("N0"),
                d.Liveness >= d.LivenessMaxCount ? "今日活跃度已满" : "每日活跃任务", Color.FromArgb(255, 211, 142), 2);
            DrawHomeMetric(g, startX + colW * 3f, rect.Y + 16f, _iconPass, "先遣电台 · Lv." + d.BattlePass.Level, d.BattlePass.WeekExp.ToString("N0"), "/ " + d.BattlePass.WeekMaxExp.ToString("N0"),
                "本周经验", Color.FromArgb(244, 200, 143), 3);
            // Live state line beneath the metrics.
            string status;
            Color statusColor;
            if (_accountBusy)
            {
                status = "● 正在向官方接口刷新实时数据…";
                statusColor = accentA;
            }
            else if (!String.IsNullOrEmpty(error))
            {
                status = "● 缓存快照 · 实时刷新失败：" + error;
                statusColor = Palette.Amber;
            }
            else if (snapshot.IsLive)
            {
                status = "● 实时数据 · " + snapshot.RefreshedAt.ToString("HH:mm:ss") + " 更新 · 每 5 分钟自动刷新（下次约 " + FormatHomeCountdown(300 - (DateTime.UtcNow - _accountLastAttemptUtc).TotalSeconds) + "）";
                statusColor = Color.FromArgb(118, 224, 188);
            }
            else
            {
                status = "● 官方启动器缓存快照 · 等待实时刷新（每 5 分钟自动重试）";
                statusColor = Palette.Amber;
            }
            float maxStatusWidth = rect.Width - 422f;
            while (status.Length > 6 && g.MeasureString(status, Fonts.Badge, 1600, StringFormat.GenericTypographic).Width > maxStatusWidth) status = status.Substring(0, status.Length - 2);
            if (status.EndsWith("…")) { } else if (status.Length < 10) { }
            Draw.Text(g, status, Fonts.Badge, statusColor, startX + 2f, rect.Y + 86f);
            DrawHomeRefreshButton(g, accentA, now);
        }

        private static string FormatHomeDuration(long ms)
        {
            if (ms <= 0) return "即将";
            TimeSpan t = TimeSpan.FromMilliseconds(ms);
            if (t.TotalHours >= 1) return ((int)t.TotalHours) + "小时" + t.Minutes + "分";
            if (t.TotalMinutes >= 1) return t.Minutes + "分" + t.Seconds + "秒";
            return Math.Max(1, t.Seconds) + "秒";
        }

        private static string FormatHomeCountdown(double seconds)
        {
            if (seconds < 0) seconds = 0;
            int s = (int)Math.Ceiling(seconds);
            return s >= 60 ? (s / 60) + "分" + (s % 60).ToString("00") + "秒" : s + "秒";
        }

        private void DrawHomeMetric(Graphics g, float x, float y, Bitmap icon, string label, string mainValue, string maxValue, string sub, Color accent, int index)
        {
            RectangleF iconRect = new RectangleF(x, y + 17f, 40f, 40f);
            if (icon != null) g.DrawImage(icon, iconRect);
            else using (SolidBrush b = new SolidBrush(Palette.Alpha(accent, 220))) g.FillEllipse(b, x + 4f, y + 21f, 32f, 32f);
            Draw.Text(g, label, Fonts.Locale, Palette.Mix(accent, Palette.Text, 0.18f), x + 47f, y + 2f);
            Draw.Text(g, mainValue, Fonts.StatValue, index == 0 ? Palette.Mix(accent, Color.White, 0.24f) : Palette.Text, x + 46f, y + 23f);
            float mw = g.MeasureString(mainValue, Fonts.StatValue, 300, StringFormat.GenericTypographic).Width;
            Draw.Text(g, maxValue, Fonts.Indicator, Palette.Muted, x + 51f + mw, y + 31f);
            Draw.Text(g, sub, Fonts.Indicator, Palette.TextSoft, x + 47f, y + 53f);
        }

        private void DrawHomeRefreshButton(Graphics g, Color accent, double now)
        {
            RectangleF r = _homeAccountRefreshRect;
            float hover = _accountRefreshHoverAnim;
            using (GraphicsPath path = new GraphicsPath())
            {
                path.AddEllipse(r);
                using (LinearGradientBrush fill = new LinearGradientBrush(r, Palette.Mix(Color.FromArgb(24, 34, 54), accent, 0.12f + hover * 0.19f), Color.FromArgb(17, 27, 44), 90f)) g.FillPath(fill, path);
                using (Pen border = new Pen(Palette.Alpha(Palette.Mix(accent, Color.White, hover * 0.25f), _accountBusy ? 70 : (int)(122 + hover * 100)), 1.15f)) g.DrawPath(border, path);
            }
            float cx = r.X + r.Width / 2f, cy = r.Y + r.Height / 2f;
            using (Pen arrow = new Pen(Palette.Mix(accent, Color.White, 0.24f + hover * 0.25f), 1.9f))
            {
                arrow.StartCap = LineCap.Round; arrow.EndCap = LineCap.Round;
                if (_accountBusy)
                {
                    float angle = (float)((now * 260.0) % 360.0);
                    g.DrawArc(arrow, cx - 9f, cy - 9f, 18f, 18f, angle, 235f);
                }
                else
                {
                    g.DrawArc(arrow, cx - 9f, cy - 9f, 18f, 18f, 42f, 285f);
                    // Arrow head at the clockwise end of the arc.
                    float a = 42f * (float)Math.PI / 180f;
                    float px = cx + 9f * (float)Math.Cos(a), py = cy + 9f * (float)Math.Sin(a);
                    g.DrawLine(arrow, px - 5.5f, py - 0.8f, px, py + 0.2f);
                    g.DrawLine(arrow, px, py + 0.2f, px + 0.6f, py - 5.4f);
                }
            }
            Draw.TextCenter(g, _accountBusy ? "刷新中" : "刷新", Fonts.Badge, Palette.Muted, new RectangleF(r.X - 2f, r.Bottom + 2f, r.Width + 4f, 17f));
        }

        private void DrawHeader(Graphics g, double now, Presentation p)
        {
            if (_cardsHidden)
            {
                DrawPureButton(g);
                DrawWindowButton(g, _closeRect, true, _closeHoverAnim);
                DrawWindowButton(g, _minRect, false, _minHoverAnim);
                return;
            }
            RectangleF iconRect = new RectangleF(42f, 29f, 42f, 42f);
            if (_appIcon != null)
            {
                g.DrawImage(_appIcon, iconRect);
            }
            else
            {
                using (GraphicsPath iconPath = Draw.RoundRect(iconRect, 12f))
                using (LinearGradientBrush iconBrush = new LinearGradientBrush(iconRect, Palette.CnA, Palette.GlA, 30f))
                    g.FillPath(iconBrush, iconPath);
            }
            Draw.Text(g, "鸣潮 · 双服切换台", Fonts.Brand, Palette.Text, 98f, 26f);
            Draw.Spaced(g, "WUTHERING WAVES   /   DUAL-SERVER DESK", Fonts.Micro, Palette.Muted, 100f, 64f, 1.03f);
            float pillW = 0f;
            string label = null;
            Color accent = Palette.Amber;
            if (_status != null)
            {
                if (_status.IsReady)
                {
                    Srv active = Regions.Parse(_status.ActiveKey);
                    label = "当前生效  ·  " + Regions.DisplayName(active);
                    accent = AccentA(active);
                }
                else
                {
                    label = _status.Heading;
                    accent = Palette.Amber;
                }
                // Keep the pill width stable between 国服 / 国际服 so the four right-aligned items do not jitter.
                float textWidth = g.MeasureString(label, Fonts.Locale, 500, StringFormat.GenericTypographic).Width;
                float stableWidth = g.MeasureString("当前生效  ·  国际服", Fonts.Locale, 500, StringFormat.GenericTypographic).Width;
                pillW = Math.Max(textWidth, stableWidth) + 39f;
            }

            LayoutHeaderButtons(pillW);
            DrawPureButton(g);
            DrawCleanupButton(g);
            DrawSettingsButton(g);
            DrawGachaButton(g);

            if (_status != null)
            {
                RectangleF pill = new RectangleF(HeaderRightEdge - pillW, 32f, pillW, 34f);
                float pulse = 0.78f + 0.22f * (float)Math.Sin(now * 2.6);
                Draw.FillRounded(g, pill, 17f, Palette.Alpha(accent, _status.IsReady ? 23 : 20));
                Draw.StrokeRounded(g, pill, 17f, Palette.Alpha(accent, _status.IsReady ? 85 : 72), 1.05f);
                using (SolidBrush dot = new SolidBrush(Palette.Alpha(accent, (int)(255f * pulse))))
                    g.FillEllipse(dot, pill.X + 15f, pill.Y + 13.2f, 7.6f, 7.6f);
                Draw.Text(g, label, Fonts.Locale, Palette.Mix(accent, Palette.Text, 0.22f), pill.X + 29f, pill.Y + 9.2f);
            }

            DrawWindowButton(g, _closeRect, true, _closeHoverAnim);
            DrawWindowButton(g, _minRect, false, _minHoverAnim);
        }

        /// <summary>Right-aligns the header items: 清理资源 / 设置 / 抽卡档案 / 当前生效, next to the fixed eye toggle.</summary>
        private void LayoutHeaderButtons(float pillWidth)
        {
            float right = HeaderRightEdge;
            if (pillWidth > 0f)
                right -= pillWidth + HeaderPillGap;
            _gachaRect.X = right - _gachaRect.Width;
            _settingsRect.X = _gachaRect.X - HeaderButtonGap - _settingsRect.Width;
            _cleanupRect.X = _settingsRect.X - HeaderButtonGap - _cleanupRect.Width;
        }

        /// <summary>Single eye-only icon button in the same top-right slot in both normal and pure modes.</summary>
        private void DrawPureButton(Graphics g)
        {
            RectangleF r = _pureRect;
            float hover = _pureHoverAnim;
            Color accent = _cardsHidden ? Palette.GlA : Palette.GlB;
            Color top = Palette.Mix(Color.FromArgb(24, 31, 51), Color.FromArgb(36, 52, 58), 0.35f + hover * 0.45f);
            Color bottom = Palette.Mix(Color.FromArgb(16, 23, 40), Color.FromArgb(24, 36, 44), 0.25f + hover * 0.4f);
            using (GraphicsPath path = Draw.RoundRect(r, 18f))
            using (LinearGradientBrush fill = new LinearGradientBrush(r, top, bottom, 90f))
                g.FillPath(fill, path);
            Draw.StrokeRounded(g, r, 18f, Palette.Alpha(accent, (int)(95f + hover * 110f)), 1.15f);
            float cx = r.X + r.Width / 2f, cy = r.Y + r.Height / 2f + 0.5f;
            Color glyph = Palette.Mix(accent, Color.White, 0.2f + hover * 0.45f);
            // Open eye when cards are visible, slashed eye when hidden; no text label.
            using (Pen pen = new Pen(glyph, 1.6f))
            {
                pen.StartCap = LineCap.Round; pen.EndCap = LineCap.Round;
                g.DrawArc(pen, cx - 8f, cy - 5.5f, 16f, 11f, 20f, 140f);
                g.DrawArc(pen, cx - 8f, cy - 5.5f, 16f, 11f, 200f, 140f);
                using (SolidBrush dot = new SolidBrush(glyph))
                    g.FillEllipse(dot, cx - 2.2f, cy - 2.2f, 4.4f, 4.4f);
                if (_cardsHidden)
                    g.DrawLine(pen, cx - 9f, cy + 7.5f, cx + 9f, cy - 7.5f);
            }
        }

        private void DrawGachaButton(Graphics g)
        {
            RectangleF r = _gachaRect;
            float hover = _gachaHoverAnim;
            Color top = Palette.Mix(Color.FromArgb(24, 31, 51), Color.FromArgb(54, 47, 50), 0.35f + hover * 0.4f);
            Color bottom = Palette.Mix(Color.FromArgb(16, 23, 40), Color.FromArgb(39, 37, 48), 0.25f + hover * 0.4f);
            using (GraphicsPath path = Draw.RoundRect(r, 18f))
            using (LinearGradientBrush fill = new LinearGradientBrush(r, top, bottom, 90f))
                g.FillPath(fill, path);
            Draw.StrokeRounded(g, r, 18f, Palette.Alpha(Palette.CnB, (int)(92f + hover * 112f)), 1.05f);
            float cx = r.X + 20f, cy = r.Y + r.Height / 2f + 1f;
            PointF[] star = new PointF[]
            {
                new PointF(cx, cy - 7f), new PointF(cx + 2.2f, cy - 2.2f), new PointF(cx + 7f, cy),
                new PointF(cx + 2.2f, cy + 2.2f), new PointF(cx, cy + 7f), new PointF(cx - 2.2f, cy + 2.2f),
                new PointF(cx - 7f, cy), new PointF(cx - 2.2f, cy - 2.2f)
            };
            using (SolidBrush b = new SolidBrush(Palette.Mix(Palette.CnB, Color.White, hover * 0.35f)))
                g.FillPolygon(b, star);
            Draw.Text(g, "抽卡档案", Fonts.SmallButton, Palette.Mix(Palette.CnB, Palette.Text, hover * 0.55f), r.X + 35f, r.Y + 8.2f);
        }

        private void DrawLauncherButton(Graphics g)
        {
            RectangleF r = _launcherRect;
            float hover = _launcherHoverAnim;
            bool running = _status != null && _status.LauncherRunning;
            Color accent = running ? Palette.Danger : Palette.Success;
            float radius = r.Height / 2f;
            Color top = Palette.Mix(Color.FromArgb(24, 31, 51), running ? Color.FromArgb(70, 42, 50) : Color.FromArgb(36, 58, 50), 0.35f + hover * 0.45f);
            Color bottom = Palette.Mix(Color.FromArgb(16, 23, 40), running ? Color.FromArgb(48, 30, 38) : Color.FromArgb(24, 40, 36), 0.25f + hover * 0.4f);
            using (GraphicsPath path = Draw.RoundRect(r, radius))
            using (LinearGradientBrush fill = new LinearGradientBrush(r, top, bottom, 90f))
                g.FillPath(fill, path);
            Draw.StrokeRounded(g, r, radius, Palette.Alpha(accent, (int)(92f + hover * 112f)), 1.05f);
            float cx = r.X + 23f, cy = r.Y + r.Height / 2f + 1f;
            Color glyph = Palette.Mix(accent, Color.White, hover * 0.35f);
            using (SolidBrush brush = new SolidBrush(glyph))
            {
                if (running)
                {
                    // Square = stop / close.
                    g.FillRectangle(brush, cx - 5.5f, cy - 5.5f, 11f, 11f);
                }
                else
                {
                    // Triangle = play / start.
                    g.FillPolygon(brush, new PointF[]
                    {
                        new PointF(cx - 5f, cy - 6.5f), new PointF(cx - 5f, cy + 6.5f), new PointF(cx + 6.5f, cy)
                    });
                }
            }
            Draw.Text(g, running ? "关闭启动器" : "启动启动器", Fonts.SmallButton,
                Palette.Mix(glyph, Palette.Text, hover * 0.5f), r.X + 42f, r.Y + 17.2f);
        }

        private void DrawCleanupButton(Graphics g)
        {
            RectangleF r = _cleanupRect;
            float hover = _cleanupHoverAnim;
            Color accent = Palette.Amber;
            Color top = Palette.Mix(Color.FromArgb(24, 31, 51), Color.FromArgb(54, 44, 40), 0.35f + hover * 0.45f);
            Color bottom = Palette.Mix(Color.FromArgb(16, 23, 40), Color.FromArgb(38, 31, 34), 0.25f + hover * 0.4f);
            using (GraphicsPath path = Draw.RoundRect(r, 18f))
            using (LinearGradientBrush fill = new LinearGradientBrush(r, top, bottom, 90f))
                g.FillPath(fill, path);
            Draw.StrokeRounded(g, r, 18f, Palette.Alpha(accent, (int)(86f + hover * 110f)), 1.05f);
            float cx = r.X + 19f, cy = r.Y + r.Height / 2f + 1f;
            Color glyph = Palette.Mix(accent, Color.White, hover * 0.4f);
            using (Pen pen = new Pen(glyph, 1.45f))
            {
                pen.StartCap = LineCap.Round; pen.EndCap = LineCap.Round; pen.LineJoin = LineJoin.Round;
                g.DrawLine(pen, cx - 5.2f, cy - 2.6f, cx + 5.2f, cy - 2.6f);
                g.DrawLine(pen, cx - 2.2f, cy - 2.6f, cx - 1.9f, cy - 5.3f);
                g.DrawLine(pen, cx + 2.2f, cy - 2.6f, cx + 1.9f, cy - 5.3f);
                g.DrawLine(pen, cx - 1.9f, cy - 5.3f, cx + 1.9f, cy - 5.3f);
                g.DrawLine(pen, cx - 4f, cy - 2.6f, cx - 3.4f, cy + 5.4f);
                g.DrawLine(pen, cx + 4f, cy - 2.6f, cx + 3.4f, cy + 5.4f);
                g.DrawLine(pen, cx - 3.4f, cy + 5.4f, cx + 3.4f, cy + 5.4f);
                g.DrawLine(pen, cx - 1.5f, cy - 0.2f, cx - 1.5f, cy + 3f);
                g.DrawLine(pen, cx + 1.5f, cy - 0.2f, cx + 1.5f, cy + 3f);
            }
            Draw.Text(g, "清理资源", Fonts.SmallButton, Palette.Mix(accent, Palette.Text, hover * 0.55f), r.X + 34f, r.Y + 8.2f);
        }

        private void DrawSettingsButton(Graphics g)
        {
            RectangleF r = _settingsRect;
            float hover = _settingsHoverAnim;
            Color accent = Color.FromArgb(157, 184, 235);
            Color top = Palette.Mix(Color.FromArgb(24, 31, 51), Color.FromArgb(37, 48, 70), 0.35f + hover * 0.45f);
            Color bottom = Palette.Mix(Color.FromArgb(16, 23, 40), Color.FromArgb(25, 35, 54), 0.25f + hover * 0.4f);
            using (GraphicsPath path = Draw.RoundRect(r, 18f))
            using (LinearGradientBrush fill = new LinearGradientBrush(r, top, bottom, 90f))
                g.FillPath(fill, path);
            Draw.StrokeRounded(g, r, 18f, Palette.Alpha(accent, (int)(84f + hover * 110f)), 1.05f);
            float cx = r.X + 19f, cy = r.Y + r.Height / 2f + 0.5f;
            Color glyph = Palette.Mix(accent, Color.White, hover * 0.4f);
            using (Pen gear = new Pen(glyph, 1.45f))
            {
                gear.StartCap = LineCap.Round; gear.EndCap = LineCap.Round;
                g.DrawEllipse(gear, cx - 4.7f, cy - 4.7f, 9.4f, 9.4f);
                for (int i = 0; i < 8; i++)
                {
                    double a = i * Math.PI / 4.0;
                    g.DrawLine(gear, cx + (float)Math.Cos(a) * 5.0f, cy + (float)Math.Sin(a) * 5.0f, cx + (float)Math.Cos(a) * 7.0f, cy + (float)Math.Sin(a) * 7.0f);
                }
            }
            Draw.Text(g, "设置", Fonts.SmallButton, Palette.Mix(accent, Palette.Text, hover * 0.55f), r.X + 34f, r.Y + 8.2f);
        }

        private void DrawAccountButton(Graphics g)
        {
            RectangleF r = _accountRect;
            float hover = _accountHoverAnim;
            Color accent = Palette.GlA;
            Color top = Palette.Mix(Color.FromArgb(24, 31, 51), Color.FromArgb(32, 57, 65), 0.35f + hover * 0.4f);
            Color bottom = Palette.Mix(Color.FromArgb(16, 23, 40), Color.FromArgb(23, 44, 54), 0.25f + hover * 0.4f);
            using (GraphicsPath path = Draw.RoundRect(r, 18f))
            using (LinearGradientBrush fill = new LinearGradientBrush(r, top, bottom, 90f))
                g.FillPath(fill, path);
            Draw.StrokeRounded(g, r, 18f, Palette.Alpha(accent, (int)(92f + hover * 112f)), 1.05f);
            float cx = r.X + 20f, cy = r.Y + r.Height / 2f;
            using (Pen bars = new Pen(Palette.Mix(accent, Color.White, hover * 0.35f), 2f))
            {
                bars.StartCap = LineCap.Round; bars.EndCap = LineCap.Round;
                float[] heights = { 5f, 9f, 13f };
                for (int i = 0; i < 3; i++)
                    g.DrawLine(bars, cx - 6f + i * 5.5f, cy + 6f, cx - 6f + i * 5.5f, cy + 6f - heights[i]);
            }
            Draw.Text(g, "实时面板", Fonts.SmallButton, Palette.Mix(accent, Palette.Text, hover * 0.55f), r.X + 35f, r.Y + 8.2f);
        }

        private void DrawWindowButton(Graphics g, RectangleF rect, bool close, float hover)
        {
            if (hover > 0.01f)
            {
                Color baseColor = close ? Palette.Danger : Color.FromArgb(42, 52, 76);
                Draw.FillRounded(g, rect, 11f, Palette.Alpha(baseColor, (int)(hover * (close ? 225f : 205f))));
            }
            Color glyph = Palette.Mix(Palette.Muted, close && hover > 0.5f ? Color.White : Palette.Text, hover * 0.92f);
            using (Pen pen = new Pen(glyph, 1.55f))
            {
                pen.StartCap = LineCap.Round;
                pen.EndCap = LineCap.Round;
                float cx = rect.X + rect.Width / 2f;
                float cy = rect.Y + rect.Height / 2f;
                if (close)
                {
                    g.DrawLine(pen, cx - 5.2f, cy - 5.2f, cx + 5.2f, cy + 5.2f);
                    g.DrawLine(pen, cx + 5.2f, cy - 5.2f, cx - 5.2f, cy + 5.2f);
                }
                else
                {
                    g.DrawLine(pen, cx - 5.4f, cy + 0.5f, cx + 5.4f, cy + 0.5f);
                }
            }
        }

        private void DrawCard(Graphics g, Srv region, RectangleF rect, double now)
        {
            int index = IndexOf(region);
            bool active = _status != null && _status.IsReady && String.Equals(_status.ActiveKey, Regions.Key(region), StringComparison.OrdinalIgnoreCase);
            bool selected = _selected == region;
            float hover = _hoverAnim[index];
            float sel = _selectAnim[index];
            Color a1 = AccentA(region);
            Color a2 = AccentB(region);
            RegionSnapshotInfo info = _status != null ? _status.For(region) : null;

            using (GraphicsPath path = Draw.RoundRect(rect, 25f))
            {
                Color top = Palette.Mix(Color.FromArgb(23, 30, 49), Color.FromArgb(32, 41, 65), hover * 0.64f);
                Color bottom = Palette.Mix(Color.FromArgb(15, 21, 36), Color.FromArgb(19, 27, 46), hover * 0.52f);
                top = Palette.Mix(top, a1, 0.035f + sel * 0.035f + (active ? 0.018f : 0f));
                bottom = Palette.Mix(bottom, a2, 0.022f + sel * 0.024f);
                using (LinearGradientBrush fill = new LinearGradientBrush(rect, top, bottom, 90f))
                    g.FillPath(fill, path);

                GraphicsState state = g.Save();
                g.SetClip(path, CombineMode.Intersect);
                int rightGlow = (int)(14f + hover * 11f + sel * 32f + (active ? 20f : 0f) + 6f * (float)Math.Sin(now * 1.8 + index));
                Draw.FillGlow(g, rect.Right - 100f, rect.Top + 150f, 185f, a1, rightGlow);
                Draw.FillGlow(g, rect.Right - 136f, rect.Top + 80f, 130f, a2, (int)(sel * 22f + (active ? 15f : 0f) + hover * 5f));
                // A very soft accent sheen along the top edge.
                RectangleF sheen = new RectangleF(rect.X + 24f, rect.Y + 1f, rect.Width - 48f, 2f);
                using (LinearGradientBrush sheenBrush = new LinearGradientBrush(sheen, Palette.Alpha(a1, 0), Palette.Alpha(a1, 0), 0f))
                {
                    ColorBlend blend = new ColorBlend(3);
                    blend.Colors = new Color[] { Palette.Alpha(a1, 0), Palette.Alpha(a1, (int)(65f * (0.25f + sel * 0.5f + (active ? 0.3f : 0f)))), Palette.Alpha(a1, 0) };
                    blend.Positions = new float[] { 0f, 0.5f, 1f };
                    sheenBrush.InterpolationColors = blend;
                    g.FillRectangle(sheenBrush, sheen);
                }
                g.Restore(state);

                DrawEmblem(g, rect.Right - 98f, rect.Top + 176f, a1, a2, active, selected, hover);

                string locale = region == Srv.China ? "CN   /   官方服务器" : "GLOBAL   /   海外官方服务器";
                Draw.Text(g, locale, Fonts.Locale, Palette.Mix(a1, Palette.Text, selected ? 0.12f : 0.28f), rect.X + 30f, rect.Top + 26f);
                string title = region == Srv.China ? "国服" : "国际服";
                Draw.Text(g, title, Fonts.CardTitle, Palette.Text, rect.X + 29f, rect.Top + 52f);
                string sub = region == Srv.China ? "国服官方启动器  ·  中国大陆区" : "国际服官方启动器  ·  海外区";
                Draw.Text(g, sub, Fonts.CardSub, Palette.TextSoft, rect.X + 30f, rect.Top + 126f);

                DrawBadge(g, rect, active, selected, a1, a2);
                DrawRedeemPill(g, region, a1);

                RectangleF divider = new RectangleF(rect.X + 30f, rect.Top + 170f, rect.Width - 60f, 1f);
                using (LinearGradientBrush line = new LinearGradientBrush(divider, Color.FromArgb(72, 91, 117, 158), Color.FromArgb(14, 91, 117, 158), 0f))
                    g.FillRectangle(line, divider);

                string version = info != null && !String.IsNullOrEmpty(info.GameVersion) ? info.GameVersion : "--";
                string tier = info != null ? GetLaunchTier(region).ToUpperInvariant() : "--";
                string size = info != null && info.GameBytes > 0 ? (info.GameBytes / 1073741824.0).ToString("0.0") + " GB" : "--";
                float statY = rect.Top + 182f;
                DrawStat(g, rect.X + 30f, statY, "游戏版本", version, a1, selected);
                DrawStat(g, rect.X + rect.Width * 0.326f, statY, "画质资源", tier, a1, selected);
                DrawStat(g, rect.X + rect.Width * 0.574f, statY, "占用空间", size, a1, selected);
                DrawIntegritySummary(g, rect, region, a1);

                DrawIndicator(g, rect, active, selected, a1);
                DrawLaunchTierSelector(g, region, rect, info, a1, a2);

                if (active)
                {
                    using (Pen halo = new Pen(Palette.Alpha(a1, 20), 9f)) g.DrawPath(halo, path);
                    using (Pen halo2 = new Pen(Palette.Alpha(a1, 35), 4.8f)) g.DrawPath(halo2, path);
                    using (LinearGradientBrush border = new LinearGradientBrush(rect, Palette.Mix(a1, Color.White, 0.08f), Palette.Mix(a2, Color.White, 0.06f), 24f))
                    using (Pen pen = new Pen(border, 2.15f))
                        g.DrawPath(pen, path);
                }
                else if (selected)
                {
                    using (Pen halo = new Pen(Palette.Alpha(a1, 15), 6f)) g.DrawPath(halo, path);
                    using (LinearGradientBrush border = new LinearGradientBrush(rect, Palette.Alpha(a1, 238), Palette.Alpha(a2, 225), 24f))
                    using (Pen pen = new Pen(border, 1.9f))
                        g.DrawPath(pen, path);
                }
                else
                {
                    Color borderColor = Palette.Mix(Color.FromArgb(38, 48, 72), Palette.Alpha(a1, 205), hover * 0.58f);
                    using (Pen pen = new Pen(borderColor, 1.15f + hover * 0.35f))
                        g.DrawPath(pen, path);
                }
            }
        }

        private void DrawEmblem(Graphics g, float cx, float cy, Color a1, Color a2, bool active, bool selected, float hover)
        {
            float energy = active ? 1f : (selected ? 0.88f : 0.52f + hover * 0.25f);
            float ringAlpha = 55f + 60f * energy;
            using (Pen ring = new Pen(Palette.Alpha(a1, (int)ringAlpha), 1.15f))
                g.DrawEllipse(ring, cx - 70f, cy - 70f, 140f, 140f);
            using (Pen ring2 = new Pen(Palette.Alpha(a2, (int)(30f + 38f * energy)), 1f))
                g.DrawEllipse(ring2, cx - 57f, cy - 57f, 114f, 114f);

            RectangleF arcRect = new RectangleF(cx - 44f, cy - 44f, 88f, 88f);
            using (Pen arc = new Pen(Palette.Alpha(Palette.Mix(a1, a2, 0.3f), (int)(150f + 95f * energy)), 5.0f))
            {
                arc.StartCap = LineCap.Round;
                arc.EndCap = LineCap.Round;
                g.DrawArc(arc, cx - 44f, cy - 44f, 88f, 88f, 130f, 224f);
            }
            using (Pen inner = new Pen(Palette.Alpha(a2, (int)(112f + 110f * energy)), 2.8f))
            {
                inner.StartCap = LineCap.Round;
                inner.EndCap = LineCap.Round;
                g.DrawArc(inner, cx - 27f, cy - 27f, 54f, 54f, -71f, 135f);
            }
            using (SolidBrush dot = new SolidBrush(Palette.Alpha(Palette.Mix(a2, Color.White, 0.22f), (int)(160f + 85f * energy))))
                g.FillEllipse(dot, cx - 4.3f, cy - 4.3f, 8.6f, 8.6f);
            using (SolidBrush satellite = new SolidBrush(Palette.Alpha(Palette.Mix(a2, Color.White, 0.2f), (int)(130f + 110f * energy))))
                g.FillEllipse(satellite, cx + 61f, cy - 35f, 6.2f, 6.2f);
            using (SolidBrush satellite2 = new SolidBrush(Palette.Alpha(a1, (int)(100f + 105f * energy))))
                g.FillEllipse(satellite2, cx - 67.5f, cy + 33f, 4f, 4f);
            using (Pen spark = new Pen(Palette.Alpha(Palette.Mix(a2, Color.White, 0.3f), (int)(190f * energy + 40f)), 1.2f))
            {
                spark.StartCap = LineCap.Round;
                spark.EndCap = LineCap.Round;
                g.DrawLine(spark, cx + 46f, cy - 59f, cx + 46f, cy - 49f);
                g.DrawLine(spark, cx + 41f, cy - 54f, cx + 51f, cy - 54f);
            }
        }

        private void DrawBadge(Graphics g, RectangleF rect, bool active, bool selected, Color a1, Color a2)
        {
            if (!active && !selected) return;
            string label = active ? "当前生效" : "已选择";
            float textW = g.MeasureString(label, Fonts.Badge, 220, StringFormat.GenericTypographic).Width;
            float dotAllowance = active ? 16f : 0f;
            float w = textW + 26f + dotAllowance;
            RectangleF badge = new RectangleF(rect.Right - 25f - w, rect.Top + 24f, w, 29f);
            if (active)
            {
                using (GraphicsPath bp = Draw.RoundRect(badge, 14.5f))
                using (LinearGradientBrush brush = new LinearGradientBrush(badge, a1, a2, 12f))
                    g.FillPath(brush, bp);
                using (SolidBrush dot = new SolidBrush(Color.FromArgb(218, 14, 21, 35)))
                    g.FillEllipse(dot, badge.X + 13f, badge.Y + 10.7f, 7.5f, 7.5f);
                Draw.Text(g, label, Fonts.Badge, Color.FromArgb(19, 23, 36), badge.X + 27f + dotAllowance - 4f, badge.Y + 7.1f);
            }
            else
            {
                Draw.FillRounded(g, badge, 14.5f, Palette.Alpha(a1, 28));
                Draw.StrokeRounded(g, badge, 14.5f, Palette.Alpha(a1, 135), 1f);
                Draw.Text(g, label, Fonts.Badge, Palette.Mix(a1, Palette.Text, 0.25f), badge.X + 13f, badge.Y + 7.1f);
            }
        }

        private void DrawRedeemPill(Graphics g, Srv region, Color accent)
        {
            RedeemCodeEntry entry = VisibleRedeemFor(region);
            if (entry == null) return;
            RectangleF r = RedeemRectFor(region);
            int idx = IndexOf(region);
            bool hover = _hoverRedeem == idx;
            bool copied = _copiedRedeem == idx && DateTime.UtcNow < _copiedRedeemUntilUtc;
            DateTime? exp = entry.ExpiresUtc;
            bool expired = exp.HasValue && exp.Value < DateTime.UtcNow;
            Color pillAccent = copied ? Palette.Success : (expired ? Palette.Amber : accent);
            Color top = Palette.Mix(Color.FromArgb(22, 29, 47), Color.FromArgb(38, 46, 66), hover ? 0.65f : 0.28f);
            Color bottom = Palette.Mix(Color.FromArgb(14, 20, 34), Color.FromArgb(25, 31, 48), hover ? 0.55f : 0.2f);
            using (GraphicsPath path = Draw.RoundRect(r, 12f))
            using (LinearGradientBrush fill = new LinearGradientBrush(r, top, bottom, 90f))
                g.FillPath(fill, path);
            Draw.StrokeRounded(g, r, 12f, Palette.Alpha(pillAccent, (int)(hover ? 175 : 105)), 1f);

            string label = copied ? "已复制 " + entry.Code : "兑换码 " + entry.Code;
            Draw.Text(g, label, Fonts.Code, Palette.Mix(pillAccent, Palette.Text, 0.55f), r.X + 11f, r.Y + 5.5f);
            string sub = copied ? "已复制到剪贴板 · 游戏内粘贴兑换" : RedeemCodeCatalog.FormatExpiry(entry, DateTime.Now);
            Draw.Text(g, sub, Fonts.CodeExpiry, expired ? Palette.Amber : Palette.TextSoft, r.X + 11f, r.Y + 23.5f);
            float ix = r.Right - 19f, iy = r.Y + 13f;
            using (Pen pen = new Pen(Palette.Alpha(pillAccent, hover ? 235 : 165), 1.3f))
            {
                g.DrawRectangle(pen, ix - 5.5f, iy - 5.5f, 8f, 8f);
                g.DrawRectangle(pen, ix - 2.5f, iy - 2.5f, 8f, 8f);
            }
        }

        private void DrawStat(Graphics g, float x, float y, string label, string value, Color accent, bool selected)
        {
            Draw.Text(g, label, Fonts.StatLabel, Palette.Muted, x, y);
            Draw.Text(g, value, Fonts.StatValue, Palette.Mix(Palette.Text, accent, selected ? 0.12f : 0.02f), x, y + 20f);
        }

        private void DrawIndicator(Graphics g, RectangleF rect, bool active, bool selected, Color accent)
        {
            float cx = rect.X + 35f;
            float cy = rect.Top + 284f;
            string label;
            Color textColor;
            bool filled = selected;
            if (active && selected)
            {
                label = "当前生效  ·  已选择";
                textColor = Palette.Mix(accent, Palette.Text, 0.18f);
            }
            else if (active)
            {
                label = "当前生效  ·  未选择";
                textColor = Palette.Mix(accent, Palette.TextSoft, 0.35f);
            }
            else if (selected)
            {
                label = "已选择  ·  启动时自动切换到此版本";
                textColor = Palette.TextSoft;
            }
            else
            {
                label = "点击选择此版本";
                textColor = Palette.Muted;
            }
            if (filled)
            {
                using (SolidBrush fill = new SolidBrush(accent))
                    g.FillEllipse(fill, cx - 4.6f, cy - 4.6f, 9.2f, 9.2f);
                using (Pen tick = new Pen(Color.FromArgb(215, 12, 18, 30), 1.35f))
                {
                    tick.StartCap = LineCap.Round;
                    tick.EndCap = LineCap.Round;
                    g.DrawLine(tick, cx - 2.1f, cy + 0.05f, cx - 0.45f, cy + 1.7f);
                    g.DrawLine(tick, cx - 0.45f, cy + 1.7f, cx + 2.4f, cy - 1.5f);
                }
            }
            else
            {
                Color ringColor = active ? accent : Palette.Faint;
                using (Pen ring = new Pen(ringColor, 1.3f))
                    g.DrawEllipse(ring, cx - 4.3f, cy - 4.3f, 8.6f, 8.6f);
            }
            Draw.Text(g, label, Fonts.Indicator, textColor, rect.X + 49f, cy - 9.2f);
        }

        private void DrawLaunchTierSelector(Graphics g, Srv region, RectangleF rect, RegionSnapshotInfo info, Color accentA, Color accentB)
        {
            if (info == null) return;
            RectangleF[] rects = LaunchTierRects(region);
            int regionOffset = IndexOf(region) * 3;
            string chosen = GetLaunchTier(region);
            Draw.Text(g, "启动档位", Fonts.Badge, Palette.Muted, rects[0].X - 57f, rects[0].Y + 5.4f);
            for (int i = 0; i < 3; i++)
            {
                string tier = LaunchTierNames[i];
                bool available = TierAvailable(region, tier);
                TierIntegrity report = IntegrityFor(region, tier);
                bool incomplete = report != null && report.Checked && !report.Complete;
                bool selected = available && chosen == tier;
                float hover = _tierHoverAnim[regionOffset + i];
                RectangleF r = rects[i];
                using (GraphicsPath path = Draw.RoundRect(r, 9f))
                {
                    if (selected)
                    {
                        Color c1 = Palette.Mix(accentA, Color.White, 0.08f + hover * 0.12f);
                        Color c2 = Palette.Mix(accentB, Color.White, 0.04f + hover * 0.08f);
                        using (LinearGradientBrush fill = new LinearGradientBrush(r, c1, c2, 12f)) g.FillPath(fill, path);
                        Draw.TextCenter(g, tier.ToUpperInvariant(), Fonts.Badge, Color.FromArgb(13, 22, 35),
                            new RectangleF(r.X, r.Y, r.Width - 15f, r.Height));
                        float tickX = r.Right - 10.5f;
                        float tickY = r.Y + r.Height / 2f;
                        using (Pen shadow = new Pen(Color.FromArgb(150, 10, 18, 30), 3.4f))
                        using (Pen tick = new Pen(Palette.Success, 1.9f))
                        {
                            shadow.StartCap = shadow.EndCap = LineCap.Round;
                            tick.StartCap = tick.EndCap = LineCap.Round;
                            foreach (Pen pen in new Pen[] { shadow, tick })
                            {
                                g.DrawLine(pen, tickX - 2.6f, tickY + 0.1f, tickX - 0.8f, tickY + 1.9f);
                                g.DrawLine(pen, tickX - 0.8f, tickY + 1.9f, tickX + 2.7f, tickY - 2.1f);
                            }
                        }
                    }
                    else if (available)
                    {
                        using (SolidBrush fill = new SolidBrush(Palette.Alpha(Palette.Mix(Color.FromArgb(22, 31, 51), accentA, 0.10f + hover * 0.14f), (int)(210 + hover * 35)))) g.FillPath(fill, path);
                        using (Pen border = new Pen(Palette.Alpha(accentA, (int)(105 + hover * 120)), 1f)) g.DrawPath(border, path);
                        Draw.TextCenter(g, tier.ToUpperInvariant(), Fonts.Badge, Palette.Mix(accentA, Color.White, 0.2f + hover * 0.3f), r);
                    }
                    else
                    {
                        using (SolidBrush fill = new SolidBrush(Color.FromArgb(18, 25, 42))) g.FillPath(fill, path);
                        using (Pen border = new Pen(incomplete ? Palette.Alpha(Palette.Amber, (int)(120 + hover * 110)) :
                            Palette.Alpha(Palette.Mix(Color.FromArgb(48, 59, 83), Palette.Amber, hover * 0.35f), 255), 1f)) g.DrawPath(border, path);
                        Draw.TextCenter(g, tier.ToUpperInvariant(), Fonts.Badge, Color.FromArgb(hover > 0.1f ? 150 : 83, hover > 0.1f ? 166 : 99, hover > 0.1f ? 190 : 127), r);
                        if (incomplete) Draw.Text(g, "!", Fonts.Badge, Palette.Amber, r.Right - 10f, r.Y + 4.5f);
                    }
                }
            }
        }

        private static string IntegrityState(TierIntegrity report)
        {
            if (report == null) return "校验中";
            if (!report.Checked) return String.IsNullOrEmpty(report.Error) ? "未校验" : "校验失败";
            if (report.Complete) return "✓完整";
            List<string> issues = new List<string>();
            if (report.Missing > 0) issues.Add("缺" + report.Missing + "项");
            if (report.SizeMismatch > 0) issues.Add("大小不符" + report.SizeMismatch + "项");
            if (report.Md5Mismatch > 0) issues.Add("MD5不符" + report.Md5Mismatch + "项");
            return issues.Count == 0 ? "不完整" : String.Join("/", issues.ToArray());
        }

        private void DrawIntegritySummary(Graphics g, RectangleF rect, Srv region, Color accent)
        {
            string[] parts = new string[3];
            for (int i = 0; i < 3; i++)
            {
                string tier = LaunchTierNames[i];
                TierIntegrity report = IntegrityFor(region, tier);
                parts[i] = tier.ToUpperInvariant() + " " + IntegrityState(report);
            }
            Draw.Text(g, "资源校验  ·  " + String.Join("    ", parts), Fonts.Indicator,
                Palette.Mix(accent, Palette.TextSoft, 0.45f), rect.X + 30f, rect.Top + 238f);
        }

        private void DrawStatusPanel(Graphics g, Presentation p, double now)
        {
            RectangleF rect = _statusRect;
            using (GraphicsPath path = Draw.RoundRect(rect, 20f))
            using (LinearGradientBrush fill = new LinearGradientBrush(rect, Color.FromArgb(19, 27, 46), Color.FromArgb(13, 20, 36), 90f))
                g.FillPath(fill, path);
            Draw.StrokeRounded(g, rect, 20f, Color.FromArgb(38, 49, 75), 1.1f);

            float cx = rect.X + 30f;
            float cy = rect.Y + 29f;
            if (p.Pulse)
            {
                float wave = (float)((now * 1.1) % 1.0);
                using (Pen ring = new Pen(Palette.Alpha(p.Accent, (int)(90f * (1f - wave))), 1.3f))
                    g.DrawEllipse(ring, cx - 7f - wave * 9f, cy - 7f - wave * 9f, 14f + wave * 18f, 14f + wave * 18f);
            }
            Draw.FillGlow(g, cx, cy, 21f, p.Accent, p.Pulse ? 78 : 48);
            using (SolidBrush dot = new SolidBrush(p.Accent))
                g.FillEllipse(dot, cx - 4.3f, cy - 4.3f, 8.6f, 8.6f);

            float textX = rect.X + 51f;
            Draw.Text(g, p.StatusTitle, Fonts.StatusTitle, Palette.Text, textX, rect.Y + 13f);
            string detail = p.StatusDetail ?? "";
            float maxDetailWidth = rect.Width - 51f - 14f;
            if (g.MeasureString(detail, Fonts.StatusDetail, 4000, StringFormat.GenericTypographic).Width > maxDetailWidth)
            {
                while (detail.Length > 1 &&
                    g.MeasureString(detail + "…", Fonts.StatusDetail, 4000, StringFormat.GenericTypographic).Width > maxDetailWidth)
                    detail = detail.Substring(0, detail.Length - 1);
                detail = detail.TrimEnd() + "…";
            }
            Draw.Text(g, detail, Fonts.StatusDetail, Palette.TextSoft, textX, rect.Y + 40f);
        }

        private void DrawPrimaryButton(Graphics g, Presentation p, double now)
        {
            RectangleF rect = PrimaryRect;
            bool enabled = p.Enabled && !_busy;
            float hover = enabled ? _buttonHoverAnim : 0f;
            float press = _pressButton ? _buttonPressAnim : 0f;
            if (enabled)
            {
                int glow = (int)(45f + hover * 35f + 7f * (float)Math.Sin(now * 2.0));
                Draw.FillGlow(g, rect.X + rect.Width / 2f, rect.Y + rect.Height / 2f + 8f, 218f, p.Accent, glow);
            }
            RectangleF drawRect = new RectangleF(rect.X, rect.Y + press * 1.6f, rect.Width, rect.Height);
            using (GraphicsPath path = Draw.RoundRect(drawRect, 19f))
            {
                if (enabled)
                {
                    Color c1 = Palette.Mix(p.ButtonA, Color.White, hover * 0.14f);
                    Color c2 = Palette.Mix(p.ButtonB, Color.White, hover * 0.1f);
                    using (LinearGradientBrush fill = new LinearGradientBrush(drawRect, c1, c2, 12f))
                        g.FillPath(fill, path);
                    GraphicsState state = g.Save();
                    g.SetClip(path, CombineMode.Intersect);
                    RectangleF gloss = new RectangleF(drawRect.X, drawRect.Y, drawRect.Width, drawRect.Height * 0.52f);
                    using (LinearGradientBrush glossBrush = new LinearGradientBrush(gloss, Color.FromArgb(52, 255, 255, 255), Color.FromArgb(0, 255, 255, 255), 90f))
                        g.FillRectangle(glossBrush, gloss);
                    g.Restore(state);
                    Draw.TextCenter(g, p.ButtonText, Fonts.Button, Color.FromArgb(15, 22, 36), drawRect);
                }
                else
                {
                    using (LinearGradientBrush fill = new LinearGradientBrush(drawRect, Color.FromArgb(25, 33, 53), Color.FromArgb(18, 25, 42), 90f))
                        g.FillPath(fill, path);
                    using (Pen border = new Pen(Color.FromArgb(43, 55, 81), 1.1f))
                        g.DrawPath(border, path);
                    Draw.TextCenter(g, p.ButtonText, Fonts.Button, Color.FromArgb(113, 127, 153), drawRect);
                }
            }
            string tier = _status != null ? GetLaunchTier(_selected) : "uhd";
            string footHint = "直启 -krqlv=" + tier + "  ·  左起：预下载 / 启动器（绿勾=已备齐）";
            Draw.TextCenter(g, footHint, Fonts.Footer, Palette.Muted,
                new RectangleF(BaseW - 500f, rect.Bottom + 8f, 456f, 20f));
        }

        private void DrawSmallButton(Graphics g, Presentation p, RectangleF rect, string text, float hover, float press, bool enabled)
        {
            RectangleF drawRect = new RectangleF(rect.X, rect.Y + press * 1.6f, rect.Width, rect.Height);
            using (GraphicsPath path = Draw.RoundRect(drawRect, 19f))
            {
                if (enabled)
                {
                    Color top = Palette.Mix(Color.FromArgb(24, 32, 53), p.ButtonA, 0.16f + hover * 0.12f);
                    Color bottom = Palette.Mix(Color.FromArgb(17, 24, 42), p.ButtonB, 0.12f + hover * 0.1f);
                    using (LinearGradientBrush fill = new LinearGradientBrush(drawRect, top, bottom, 90f))
                        g.FillPath(fill, path);
                    using (Pen border = new Pen(Palette.Alpha(Palette.Mix(p.ButtonA, Color.White, hover * 0.2f), (int)(135f + hover * 80f)), 1.2f))
                        g.DrawPath(border, path);
                    Draw.TextCenter(g, text, Fonts.SmallButton, Palette.Mix(p.ButtonA, Color.White, 0.42f + hover * 0.3f), drawRect);
                }
                else
                {
                    using (LinearGradientBrush fill = new LinearGradientBrush(drawRect, Color.FromArgb(24, 32, 51), Color.FromArgb(17, 24, 41), 90f))
                        g.FillPath(fill, path);
                    using (Pen border = new Pen(Color.FromArgb(43, 55, 81), 1.1f))
                        g.DrawPath(border, path);
                    Draw.TextCenter(g, text, Fonts.SmallButton, Color.FromArgb(104, 119, 146), drawRect);
                }
            }
        }

        private void DrawPredownloadButton(Graphics g, Presentation p, double now)
        {
            if (!_predownloadVisible) return;
            bool enabled = p.PredownloadEnabled && !_busy;
            float hover = enabled ? _predownloadHoverAnim : 0f;
            float press = _pressPredownload ? _predownloadPressAnim : 0f;
            RectangleF rect = _predownloadRect;
            float cx = rect.X + rect.Width / 2f;
            float cy = rect.Y + rect.Height / 2f + press * 1.6f;
            float r = 27f;

            Draw.FillGlow(g, cx, cy, r + 16f, p.Accent, (int)(34f + hover * 28f));
            using (GraphicsPath circle = new GraphicsPath())
            {
                circle.AddEllipse(cx - r, cy - r, r * 2f, r * 2f);
                Color top = Palette.Mix(Color.FromArgb(24, 32, 53), p.ButtonA, 0.18f + hover * 0.14f);
                Color bottom = Palette.Mix(Color.FromArgb(17, 24, 42), p.ButtonB, 0.12f + hover * 0.1f);
                using (LinearGradientBrush fill = new LinearGradientBrush(new RectangleF(cx - r, cy - r, r * 2f, r * 2f), top, bottom, 90f))
                    g.FillPath(fill, circle);
                using (Pen border = new Pen(Palette.Alpha(Palette.Mix(p.ButtonA, Color.White, hover * 0.2f), (int)(150f + hover * 80f)), 1.4f))
                    g.DrawPath(border, circle);
            }

            // Download arrow: shaft + chevron + tray, matching the official launcher icon.
            Color iconColor = enabled ? Palette.Mix(p.ButtonA, Color.White, 0.5f + hover * 0.25f) : Color.FromArgb(104, 119, 146);
            using (Pen arrow = new Pen(iconColor, 2.6f))
            {
                arrow.StartCap = LineCap.Round; arrow.EndCap = LineCap.Round;
                arrow.LineJoin = LineJoin.Round;
                g.DrawLine(arrow, cx, cy - 12f, cx, cy + 4f);
                g.DrawLine(arrow, cx - 8f, cy - 4f, cx, cy + 4f);
                g.DrawLine(arrow, cx + 8f, cy - 4f, cx, cy + 4f);
                arrow.Width = 2.2f;
                g.DrawLine(arrow, cx - 10f, cy + 11f, cx + 10f, cy + 11f);
            }

            if (_predownloadComplete)
            {
                float bx = cx + 19f, by = cy + 18f, br = 10f;
                using (SolidBrush badge = new SolidBrush(Palette.Success)) g.FillEllipse(badge, bx - br, by - br, br * 2f, br * 2f);
                using (Pen ring = new Pen(Color.FromArgb(18, 24, 40), 1.6f)) g.DrawEllipse(ring, bx - br, by - br, br * 2f, br * 2f);
                using (Pen tick = new Pen(Color.White, 2.4f))
                {
                    tick.StartCap = LineCap.Round; tick.EndCap = LineCap.Round;
                    g.DrawLine(tick, bx - 4.5f, by, bx - 1f, by + 3.6f);
                    g.DrawLine(tick, bx - 1f, by + 3.6f, bx + 5f, by - 3.6f);
                }
            }
        }

        private void DrawFooter(Graphics g)
        {
            Color dotColor = _updateBadge ? Palette.Success : Palette.Amber;
            using (SolidBrush dot = new SolidBrush(Color.FromArgb(_updateBadge ? 220 : 156, dotColor)))
                g.FillEllipse(dot, 45f, 736f, 5f, 5f);
            string footerHint = String.IsNullOrEmpty(_updateHint)
                ? "启动即自动核对官方版本  ·  更新由本软件完成" : _updateHint;
            bool showingNotice = _notice.Length > 0 && _clock.Elapsed.TotalSeconds < _noticeUntil;
            if (showingNotice)
            {
                footerHint = _notice;
                while (footerHint.Length > 4 && g.MeasureString(footerHint, Fonts.Footer, 1200, StringFormat.GenericTypographic).Width > 900f)
                    footerHint = footerHint.Substring(0, footerHint.Length - 2);
            }
            Draw.Text(g, footerHint, Fonts.Footer,
                showingNotice ? Palette.Mix(Palette.Success, Palette.TextSoft, 0.25f) :
                (_updateBadge ? Palette.Mix(Palette.Success, Palette.TextSoft, 0.35f) : Palette.Muted), 58f, 730f);
            Draw.TextRight(g, "←  →  选择      Enter  启动      F5  刷新状态与账号", Fonts.Footer, Palette.Muted, BaseW - 44f, 730f);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            PointF p = DesignPoint(e.Location);
            _hoverCard = !_cardsHidden ? (_cnRect.Contains(p) ? 0 : (_glRect.Contains(p) ? 1 : -1)) : -1;
            _hoverClose = _closeRect.Contains(p);
            _hoverMin = _minRect.Contains(p);
            _hoverPure = _pureRect.Contains(p);
            _hoverGacha = !_cardsHidden && _gachaRect.Contains(p) && !_busy;
            _hoverLauncher = !_cardsHidden && _launcherRect.Contains(p) && !_busy;
            _hoverSettings = !_cardsHidden && _settingsRect.Contains(p) && !_busy;
            _hoverCleanup = !_cardsHidden && _cleanupRect.Contains(p) && !_busy;
            _hoverRedeem = -1;
            if (!_cardsHidden && !_busy)
            {
                if (VisibleRedeemFor(Srv.China) != null && RedeemRectFor(Srv.China).Contains(p)) _hoverRedeem = 0;
                else if (VisibleRedeemFor(Srv.Global) != null && RedeemRectFor(Srv.Global).Contains(p)) _hoverRedeem = 1;
            }
            _hoverAccount = false;
            _hoverAccountRefresh = _homeAccountRefreshRect.Contains(p) && !_accountBusy;
            _hoverTier = -1;
            Srv hoverTierRegion; string hoverTierName;
            if (!_busy && _status != null && HitLaunchTier(p, out hoverTierRegion, out hoverTierName) && _status.For(hoverTierRegion) != null)
                _hoverTier = IndexOf(hoverTierRegion) * 3 + Array.IndexOf(LaunchTierNames, hoverTierName);
            Presentation presentation = BuildPresentation();
            bool buttonUnder = PrimaryRect.Contains(p) && presentation.Enabled;
            bool predownloadUnder = _predownloadRect.Contains(p) && _predownloadVisible && presentation.PredownloadEnabled;
            _hoverButton = buttonUnder;
            _hoverPredownload = predownloadUnder;
            if (!buttonUnder && _pressButton) _pressButton = false;
            if (!predownloadUnder && _pressPredownload) _pressPredownload = false;
            if (buttonUnder || predownloadUnder || _hoverGacha || _hoverLauncher || _hoverSettings || _hoverCleanup ||
                _hoverPure || _hoverRedeem >= 0 || _hoverAccountRefresh || _hoverTier >= 0 || _hoverCard >= 0 || _hoverClose || _hoverMin)
                Cursor = Cursors.Hand;
            else if (p.Y < 104f)
                Cursor = Cursors.SizeAll;
            else
                Cursor = Cursors.Default;
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            _hoverCard = -1;
            _hoverButton = false;
            _pressButton = false;
            _hoverPredownload = false;
            _pressPredownload = false;
            _hoverClose = false;
            _hoverMin = false;
            _hoverGacha = false;
            _hoverLauncher = false;
            _hoverSettings = false;
            _hoverCleanup = false;
            _hoverPure = false;
            _hoverRedeem = -1;
            _pressRedeem = -1;
            _hoverAccount = false;
            _hoverAccountRefresh = false;
            _hoverTier = -1;
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left) return;
            Focus();
            PointF p = DesignPoint(e.Location);
            if (_closeRect.Contains(p)) { MinimizeToBackground(); return; }
            if (_minRect.Contains(p)) { WindowState = FormWindowState.Minimized; return; }
            if (_pureRect.Contains(p)) { ToggleCardsHidden(); return; }
            if (_cardsHidden)
            {
                if (p.Y < 104f)
                {
                    NativeMethods.ReleaseCapture();
                    NativeMethods.SendMessage(Handle, 0xA1, new IntPtr(2), IntPtr.Zero);
                }
                return;
            }
            if (!_busy)
            {
                if (VisibleRedeemFor(Srv.China) != null && RedeemRectFor(Srv.China).Contains(p)) { _pressRedeem = 0; return; }
                if (VisibleRedeemFor(Srv.Global) != null && RedeemRectFor(Srv.Global).Contains(p)) { _pressRedeem = 1; return; }
            }
            if (PrimaryRect.Contains(p))
            {
                if (BuildPresentation().Enabled) _pressButton = true;
                return;
            }
            if (_predownloadRect.Contains(p) && _predownloadVisible)
            {
                if (BuildPresentation().PredownloadEnabled) _pressPredownload = true;
                return;
            }
            if (_gachaRect.Contains(p)) { OpenGacha(); return; }
            if (_launcherRect.Contains(p)) { ToggleLauncher(); return; }
            if (_settingsRect.Contains(p)) { OpenSettings(); return; }
            if (_cleanupRect.Contains(p)) { OpenCleanup(); return; }
            if (_homeAccountRefreshRect.Contains(p)) { StartHomeAccountRefresh(); return; }
            if (p.Y < 104f)
            {
                NativeMethods.ReleaseCapture();
                NativeMethods.SendMessage(Handle, 0xA1, new IntPtr(2), IntPtr.Zero);
            }
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (e.Button != MouseButtons.Left) return;
            PointF p = DesignPoint(e.Location);
            bool launchPressed = _pressButton;
            bool predownloadPressed = _pressPredownload;
            int redeemPressed = _pressRedeem;
            _pressButton = false;
            _pressPredownload = false;
            _pressRedeem = -1;
            if (redeemPressed >= 0)
            {
                Srv redeemRegion = redeemPressed == 0 ? Srv.China : Srv.Global;
                RectangleF rr = RedeemRectFor(redeemRegion);
                if (rr.Contains(p) && VisibleRedeemFor(redeemRegion) != null) CopyRedeem(redeemRegion);
                return;
            }
            if (_cardsHidden) return;
            if (launchPressed && PrimaryRect.Contains(p))
            {
                TriggerPrimary();
                return;
            }
            if (predownloadPressed && _predownloadRect.Contains(p) && _predownloadVisible)
            {
                TriggerPredownload();
                return;
            }
            if (_busy) return;
            Srv tierRegion; string tierName;
            if (HitLaunchTier(p, out tierRegion, out tierName) && _status != null && _status.For(tierRegion) != null)
            {
                SelectLaunchTier(tierRegion, tierName);
                return;
            }
            if (_cnRect.Contains(p)) SelectRegion(Srv.China);
            else if (_glRect.Contains(p)) SelectRegion(Srv.Global);
        }

        private void SelectRegion(Srv region)
        {
            if (_selected == region) return;
            _selected = region;
            _autoFollowActive = false;
            RefreshSelectionDependentChecks();
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (e.KeyCode == Keys.F5)
            {
                RefreshStatus(true);
                StartHomeAccountRefresh();
                StartRedeemRefresh(true);
                e.Handled = true;
            }
            else if (e.Control && e.KeyCode == Keys.Oemcomma)
            {
                OpenSettings();
                e.Handled = true;
            }
            else if (e.KeyCode == Keys.Left || e.KeyCode == Keys.A || e.KeyCode == Keys.Tab)
            {
                SelectRegion(Srv.China);
                e.Handled = true;
                e.SuppressKeyPress = true;
            }
            else if (e.KeyCode == Keys.Right || e.KeyCode == Keys.D)
            {
                SelectRegion(Srv.Global);
                e.Handled = true;
                e.SuppressKeyPress = true;
            }
            else if (e.KeyCode == Keys.Enter || e.KeyCode == Keys.Space)
            {
                if (BuildPresentation().Enabled)
                {
                    e.Handled = true;
                    e.SuppressKeyPress = true;
                    TriggerPrimary();
                }
            }
            else if (e.KeyCode == Keys.H)
            {
                ToggleCardsHidden();
                e.Handled = true;
            }
            else if (e.KeyCode == Keys.Escape)
            {
                if (_cardsHidden) ToggleCardsHidden();
                else WindowState = FormWindowState.Minimized;
                e.Handled = true;
            }
            else if (e.KeyCode == Keys.G)
            {
                OpenGacha();
                e.Handled = true;
            }
        }

        /// <summary>
        /// Toggle the official launcher: start it for the selected region (switching the
        /// active entry first when needed) when none is running, or close only launcher
        /// processes when one is running. The game, updater, anti-cheat and unrelated
        /// processes are never touched.
        /// </summary>
        private void ToggleLauncher()
        {
            if (_busy) return;
            RefreshStatus(false);
            if (_status == null || !_status.IsReady)
            {
                ShowInfo("暂时不能操作启动器", _status == null ? "尚未读取到环境状态。" : _status.Detail, MessageBoxIcon.Information);
                return;
            }
            if (_status.LauncherRunning)
            {
                KillGameResult result = null;
                SetBusy("正在关闭官方启动器…");
                try
                {
                    result = _manager.TerminateLauncherProcesses(1200);
                }
                catch (SwitchException ex)
                {
                    ClearBusy();
                    RefreshStatus(false);
                    ShowInfo("未关闭启动器", ex.Message, MessageBoxIcon.Information);
                    return;
                }
                catch (Exception ex)
                {
                    _manager.Log("UI KILL-LAUNCHER error: " + ex);
                    ClearBusy();
                    RefreshStatus(false);
                    ShowInfo("关闭启动器时出错", ex.Message + "\n\n详细信息已写入管理日志。", MessageBoxIcon.Error);
                    return;
                }
                finally
                {
                    if (_busy) ClearBusy();
                    RefreshStatus(false);
                }
                if (result == null) return;
                InvalidateIntegrity();
                StartIntegrityCheck();
                if (result.Stopped > 0 && result.RemainingMain.Count == 0)
                    ShowNotice("官方启动器已结束，共关闭 " + result.Stopped + " 个进程。");
                else
                    ShowInfo("未能完全关闭", "部分启动器进程仍在运行：" +
                        (result.RemainingMain.Count > 0 ? String.Join("、", result.RemainingMain.ToArray()) : "未知进程") +
                        (result.AccessDenied ? "\n\n权限不足，请以管理员身份运行切换台后重试。" : ""), MessageBoxIcon.Warning);
                return;
            }

            Srv target = _selected;
            Srv active = Regions.Parse(_status.ActiveKey);
            if (_status.UpdaterRunning)
            {
                ShowInfo("启动器正在更新", "官方更新程序正在运行，请等待更新完成后再启动启动器。", MessageBoxIcon.Information);
                return;
            }
            if (target != active)
            {
                if (_status.GameRunning)
                {
                    ShowInfo("请先退出游戏", "切换当前目录入口前，请先退出正在运行的游戏客户端。", MessageBoxIcon.Information);
                    return;
                }
                try
                {
                    _manager.SwitchTo(target);
                    RefreshStatus(false);
                    InvalidateIntegrity();
                    StartIntegrityCheck();
                }
                catch (SwitchException ex)
                {
                    RefreshStatus(false);
                    ShowInfo("未能切换到" + Regions.DisplayName(target), ex.Message, MessageBoxIcon.Warning);
                    return;
                }
                catch (Exception ex)
                {
                    _manager.Log("UI LAUNCH-SWITCH error: " + ex);
                    RefreshStatus(false);
                    ShowInfo("切换时出错", ex.Message + "\n\n详细信息已写入管理日志。", MessageBoxIcon.Error);
                    return;
                }
            }
            SetBusy("正在启动" + Regions.DisplayName(target) + "官方启动器…");
            try
            {
                _manager.LaunchOfficial(target);
                ClearBusy();
                RefreshStatus(false);
                // The official launcher may verify/repair resources while it is open.
                InvalidateIntegrity();
                ShowNotice("已启动" + Regions.DisplayName(target) + "官方启动器。");
            }
            catch (SwitchException ex)
            {
                ClearBusy();
                RefreshStatus(false);
                ShowInfo("未能启动启动器", ex.Message, MessageBoxIcon.Warning);
            }
            catch (Exception ex)
            {
                _manager.Log("UI LAUNCH-OFFICIAL error: " + ex);
                ClearBusy();
                RefreshStatus(false);
                ShowInfo("启动启动器时出错", ex.Message, MessageBoxIcon.Error);
            }
        }

        private void OpenGacha()
        {
            if (_busy) return;
            try
            {
                using (GachaForm form = new GachaForm())
                {
                    form.ShowDialog(this);
                }
            }
            catch (Exception ex)
            {
                _manager.Log("UI gacha error: " + ex);
                ShowInfo("无法打开抽卡档案", ex.Message, MessageBoxIcon.Warning);
            }
            Invalidate();
        }

        internal Color BackgroundAccent
        {
            get { return AccentA(_selected); }
        }

        /// <summary>X hides the main window to the tray; the tray icon itself is always resident.</summary>
        private void MinimizeToBackground()
        {
            if (IsDisposed || !IsHandleCreated) return;
            try
            {
                ShowResidentTray();
                if (_predownloadForm != null && !_predownloadForm.IsDisposed) _predownloadForm.Hide();
                Hide();
                _manager.Log("WINDOW main and gacha minimized to system tray");
            }
            catch (Exception ex)
            {
                _manager.Log("UI background dock error: " + ex.Message);
                Show();
            }
        }

        internal void RestoreFromBackground()
        {
            if (IsDisposed) return;
            Show();
            if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
            if (_predownloadForm != null && !_predownloadForm.IsDisposed) _predownloadForm.Show();
            BringToFront();
            Activate();
            Invalidate();
            _manager.Log("WINDOW restored from system tray");
        }

        internal void ExitFromBackground()
        {
            if (IsDisposed) return;
            _manager.Log("EXIT requested from background dock menu");
            Close();
        }

        private void OpenAccount()
        {
            if (_busy) return;
            try
            {
                using (AccountForm form = new AccountForm())
                    form.ShowDialog(this);
            }
            catch (Exception ex)
            {
                _manager.Log("UI account error: " + ex);
                ShowInfo("无法打开实时账号面板", ex.Message, MessageBoxIcon.Warning);
            }
            Invalidate();
        }

        private void OpenSettings()
        {
            if (_busy) return;
            try
            {
                using (SettingsForm form = new SettingsForm())
                {
                    if (form.ShowDialog(this) == DialogResult.OK)
                    {
                        _manager = new Manager(ManagerOptions.Defaults());
                        LoadLaunchTierPreferences();
                        _status = null;
                        _selectionInitialized = false;
                        RefreshStatus(true);
                        _integrity.Clear();
                        InvalidateIntegrity();
                        StartIntegrityCheck();
                        _accountSnapshots.Clear();
                        _accountSessions.Clear();
                        _accountErrors.Clear();
                        SeedHomeAccountCache();
                        _accountLastAttemptUtc = DateTime.MinValue;
                        StartHomeAccountRefresh();
                    }
                }
            }
            catch (Exception ex)
            {
                _manager.Log("UI settings error: " + ex);
                ShowInfo("无法打开路径设置", ex.Message, MessageBoxIcon.Warning);
            }
            Invalidate();
        }

        private void OpenCleanup()
        {
            if (_busy) return;
            if (_predownloadForm != null && !_predownloadForm.IsDisposed && _predownloadForm.Visible)
            {
                ShowInfo("请先关闭预下载窗口", "预下载窗口仍在运行，关闭后再清理画质资源，避免与缓存写入冲突。", MessageBoxIcon.Information);
                return;
            }
            try
            {
                using (TierCleanupForm form = new TierCleanupForm(_manager))
                {
                    form.ShowDialog(this);
                    bool changed = false;
                    foreach (string key in form.RemovedKeys)
                    {
                        int split = key.IndexOf(':');
                        if (split <= 0) continue;
                        Srv region = Regions.Parse(key.Substring(0, split));
                        string tier = key.Substring(split + 1);
                        string current;
                        if (_launchTierPreferences.TryGetValue(region, out current) &&
                            String.Equals(current, tier, StringComparison.OrdinalIgnoreCase))
                        {
                            _launchTierPreferences.Remove(region);
                            changed = true;
                        }
                    }
                    if (changed) SaveLaunchTierPreferences();
                    if (form.RemovedKeys.Count > 0)
                    {
                        _integrity.Clear();
                        InvalidateIntegrity();
                        RefreshStatus(false);
                        StartIntegrityCheck();
                        StartUpdateCheck();
                    }
                }
            }
            catch (Exception ex)
            {
                _manager.Log("UI cleanup error: " + ex);
                ShowInfo("无法打开清理资源窗口", ex.Message, MessageBoxIcon.Warning);
            }
            Invalidate();
        }

        private void SetBusy(string text)
        {
            _busy = true;
            _busyText = text;
            _busyDetail = "";
            _pressButton = false;
            _pressPredownload = false;
            Cursor = Cursors.WaitCursor;
            Invalidate();
            // Paint the busy state once; do not pump the message queue here. The continuous
            // background animation used to re-post timer/paint messages forever, so
            // Application.DoEvents() never returned and switching stayed stuck.
            Update();
        }

        private void ClearBusy()
        {
            _busy = false;
            _busyText = "";
            _busyDetail = "";
            Cursor = Cursors.Default;
        }

        private void TriggerPrimary()
        {
            if (_busy) return;
            RefreshStatus(false);
            Presentation p = BuildPresentation();
            if (!p.Enabled)
            {
                if (_status != null && !_status.IsReady)
                    ShowInfo("暂时不能整理", _status.Detail + "\n\n请先退出游戏与官方启动器后重试。", MessageBoxIcon.Information);
                return;
            }
            if (_status == null) return;
            if (!_status.IsReady)
            {
                RunMigration();
                return;
            }
            if (p.KillMode)
            {
                ConfirmAndKillGame();
                return;
            }
            if (p.UpdateMode)
            {
                TriggerGameUpdate();
                return;
            }
            Srv target = _selected;
            string targetKey = Regions.Key(target);
            if (_status.UpdaterRunning)
            {
                RefreshStatus(false);
                return;
            }

            bool launched = false;
            try
            {
                if (!String.Equals(_status.ActiveKey, targetKey, StringComparison.OrdinalIgnoreCase))
                {
                    SetBusy("正在切换到" + Regions.DisplayName(target) + "…");
                    ManagerStatus switched = _manager.SwitchTo(target);
                    _status = switched;
                    _selected = target;
                    _autoFollowActive = false;
                    RefreshStatus(true);
                }
                if (_status.GameRunning)
                {
                    ShowInfo("游戏正在运行", "检测到游戏已经启动，本次不会重复启动。", MessageBoxIcon.Information);
                    return;
                }
                string launchTier = GetLaunchTier(target);
                if (!HasFreshIntegrity(target, launchTier))
                    SetBusy("正在校验 " + launchTier.ToUpperInvariant() + " 资源完整性…");
                if (!ConfirmTierIntegrity(target, launchTier)) return;
                SetBusy("正在启动" + Regions.DisplayName(target) + "游戏…");
                _manager.LaunchGameDirect(target, launchTier);
                launched = true;
            }
            catch (SwitchException ex)
            {
                _manager.Log("UI ACTION blocked: " + ex.Message);
                ClearBusy();
                RefreshStatus(false);
                ShowInfo("操作未完成", ex.Message, MessageBoxIcon.Warning);
                return;
            }
            catch (Exception ex)
            {
                _manager.Log("UI ACTION error: " + ex);
                ClearBusy();
                RefreshStatus(false);
                ShowInfo("操作未完成", "发生了意外错误：" + ex.Message + "\n\n详细信息已写入管理日志。", MessageBoxIcon.Error);
                return;
            }
            finally
            {
                if (_busy) ClearBusy();
                RefreshStatus(false);
            }
            if (launched)
            {
                Thread.Sleep(500);
                RefreshStatus(false);
            }
        }

        private void ConfirmAndKillGame()
        {
            if (_busy || _status == null || !_status.GameRunning) return;
            string name = _status.ActiveKey == null ? "游戏" : Regions.DisplayName(Regions.Parse(_status.ActiveKey));
            DialogResult answer = ModernMessageBox.Show(this,
                "即将结束" + name + "游戏客户端及其辅助进程。\n\n" +
                "· 未保存的游戏进度可能丢失\n" +
                "· 只结束游戏进程树，不会关闭官方启动器、更新器或反作弊服务\n\n确认要强制关闭游戏吗？",
                "关闭游戏", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2);
            if (answer != DialogResult.Yes) return;
            KillGameResult result = null;
            SetBusy("正在关闭游戏客户端…");
            try
            {
                result = _manager.TerminateGameProcesses(1400);
            }
            catch (SwitchException ex)
            {
                ClearBusy();
                RefreshStatus(false);
                ShowInfo("未关闭游戏", ex.Message, MessageBoxIcon.Information);
                return;
            }
            catch (Exception ex)
            {
                _manager.Log("UI KILL-GAME error: " + ex);
                ClearBusy();
                RefreshStatus(false);
                ShowInfo("关闭游戏时出错", ex.Message + "\n\n详细信息已写入管理日志。", MessageBoxIcon.Error);
                return;
            }
            finally
            {
                if (_busy) ClearBusy();
                RefreshStatus(false);
            }
            if (result == null) return;
            if (result.GameClosed) return;
            if (result.AccessDenied || result.RemainingMain.Count > 0)
            {
                string pending = result.RemainingMain.Count > 0 ? String.Join("、", result.RemainingMain.ToArray()) : "游戏主进程";
                DialogResult elevate = ModernMessageBox.Show(this,
                    "普通权限未能结束受保护的游戏进程：" + pending + "。\n\n" +
                    "是否请求管理员权限并强制结束？\nWindows 将显示权限确认窗口；取消授权则不会结束任何进程。",
                    "需要管理员权限", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button1);
                if (elevate == DialogResult.Yes) RunElevatedGameKill();
                return;
            }
            ShowInfo("未能关闭游戏", "未能结束游戏进程。" +
                (result.Errors.Count > 0 ? "\n\n" + String.Join("\n", result.Errors.ToArray()) : "") +
                "\n\n请打开任务管理器手动结束。", MessageBoxIcon.Warning);
        }

        private bool RunElevatedGameKill()
        {
            string resultFile = Path.Combine(Path.GetTempPath(), "wuwa-switch-kill-" + Guid.NewGuid().ToString("N") + ".txt");
            try
            {
                ProcessStartInfo psi = new ProcessStartInfo(Application.ExecutablePath, "--kill-game-elevated \"" + resultFile + "\"");
                psi.UseShellExecute = true;
                psi.Verb = "runas";
                psi.WorkingDirectory = AppDomain.CurrentDomain.BaseDirectory;
                using (Process helper = Process.Start(psi))
                {
                    if (helper != null && !helper.WaitForExit(20000))
                    {
                        try { helper.Kill(); } catch { }
                    }
                }
                string report = File.Exists(resultFile) ? File.ReadAllText(resultFile) : "管理员辅助进程未返回结果。";
                try { if (File.Exists(resultFile)) File.Delete(resultFile); } catch { }
                RefreshStatus(false);
                if (_status != null && !_status.GameRunning)
                {
                    _manager.Log("KILL-GAME elevated completed; " + report);
                    return true;
                }
                ShowInfo("仍需手动处理", "管理员权限辅助进程也未能关闭游戏。\n\n" + report, MessageBoxIcon.Warning);
            }
            catch (Win32Exception ex)
            {
                if (ex.NativeErrorCode == 1223)
                    ShowInfo("已取消", "没有授予管理员权限，因此未结束受保护的游戏进程。", MessageBoxIcon.Information);
                else
                    ShowInfo("无法请求管理员权限", ex.Message, MessageBoxIcon.Warning);
            }
            catch (Exception ex)
            {
                _manager.Log("UI elevated kill error: " + ex);
                ShowInfo("关闭游戏时出错", ex.Message, MessageBoxIcon.Error);
            }
            return false;
        }

        private void TriggerPredownload()
        {
            if (_busy) return;
            try
            {
                // Modeless: downloading runs in the background window while the main form
                // stays clickable, so launching the game (or changing selection) is never blocked.
                if (_predownloadForm != null && !_predownloadForm.IsDisposed)
                {
                    if (_predownloadForm.WindowState == FormWindowState.Minimized)
                        _predownloadForm.WindowState = FormWindowState.Normal;
                    _predownloadForm.Activate();
                    return;
                }
                PredownloadForm form = new PredownloadForm(_manager.Options, _selected, GetLaunchTier(_selected));
                form.FormClosed += delegate
                {
                    if (ReferenceEquals(_predownloadForm, form)) _predownloadForm = null;
                    try { form.Dispose(); } catch { }
                    InvalidateIntegrity();
                    StartIntegrityCheck();
                    StartUpdateCheck();
                    Invalidate();
                };
                _predownloadForm = form;
                form.Show(this);
            }
            catch (Exception ex)
            {
                _manager.Log("UI PREDOWNLOAD error: " + ex);
                ShowInfo("无法打开预下载窗口", ex.Message, MessageBoxIcon.Warning);
            }
            Invalidate();
        }

        /// <summary>The primary button performs the update when local and official versions differ.</summary>
        private void TriggerGameUpdate()
        {
            if (_busy) return;
            try
            {
                Action<bool, string> completed = delegate(bool success, string message)
                {
                    try
                    {
                        if (IsDisposed || !IsHandleCreated) return;
                        BeginInvoke(new Action(delegate
                        {
                            if (IsDisposed) return;
                            InvalidateIntegrity();
                            StartIntegrityCheck();
                            StartUpdateCheck();
                            if (success) ShowNotice(message);
                            else ShowInfo("更新未完成", message, MessageBoxIcon.Warning);
                            Invalidate();
                        }));
                    }
                    catch { }
                };
                using (GameUpdateForm form = new GameUpdateForm(_manager.Options, _selected, GetLaunchTier(_selected), completed))
                    form.ShowDialog(this);
                InvalidateIntegrity();
                StartIntegrityCheck();
                StartUpdateCheck();
            }
            catch (Exception ex)
            {
                _manager.Log("UI GAME UPDATE error: " + ex);
                ShowInfo("无法打开更新窗口", ex.Message, MessageBoxIcon.Warning);
            }
            Invalidate();
        }

        private void RunMigration()
        {
            RefreshStatus(false);
            if (_status == null) return;
            if (_status.GameRunning || _status.UpdaterRunning)
            {
                ShowInfo("请先退出游戏和更新程序", "首次整理需要独占移动两套游戏目录。请保存并退出游戏，等待官方更新完成后重试。", MessageBoxIcon.Information);
                return;
            }
            if (_status.LauncherRunning)
            {
                ShowInfo("请先退出官方启动器", "检测到官方启动器仍在运行。请从任务栏或系统托盘完全退出后重试。\n\n为避免打断官方校验或更新，本工具不会自动关闭官方进程。", MessageBoxIcon.Information);
                return;
            }
            Srv initial = _selected;
            DialogResult answer = ModernMessageBox.Show(this,
                "首次整理会把国服、国际服的游戏数据分别移入统一管理区，并在两个官方启动器目录中建立可切换的目录入口。\n\n" +
                "· 不会删除游戏文件，也不会改动官方启动器程序\n· 当前生效版本：" + Regions.DisplayName(initial) + "\n" +
                "· 以后请从本工具启动版本，资源下载与版本更新全部由本软件完成\n\n确认现在整理吗？",
                "首次整理目录", MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2);
            if (answer != DialogResult.Yes) return;
            Srv detected = GuessInitialRegion();
            initial = detected;
            SetBusy("正在整理目录…");
            try
            {
                ManagerStatus result = _manager.Migrate(initial);
                _status = result;
                _selected = initial;
                _autoFollowActive = false;
                ClearBusy();
                RefreshStatus(true);
                ShowNotice("目录整理完成，当前由唯一活动入口指向" + Regions.DisplayName(initial) + "。");
            }
            catch (SwitchException ex)
            {
                _manager.Log("UI migrate blocked: " + ex.Message);
                ClearBusy();
                RefreshStatus(false);
                ShowInfo("目录整理未完成", ex.Message, MessageBoxIcon.Warning);
            }
            catch (Exception ex)
            {
                _manager.Log("UI migrate error: " + ex);
                ClearBusy();
                RefreshStatus(false);
                ShowInfo("目录整理未完成", "发生了意外错误：" + ex.Message + "\n\n请查阅管理日志。", MessageBoxIcon.Error);
            }
        }

        private void ShowInfo(string title, string message, MessageBoxIcon icon)
        {
            if (!Visible) return;
            ModernMessageBox.Show(this, message, title, MessageBoxButtons.OK, icon);
        }

        /// <summary>Shows a routine success message in the footer instead of a modal popup.</summary>
        private void ShowNotice(string message)
        {
            _notice = (message ?? "").Replace("\r", " ").Replace("\n", " ");
            _noticeUntil = _clock.Elapsed.TotalSeconds + 6.0;
            _manager.Log("UI NOTICE " + _notice);
            Invalidate();
        }

        /// <summary>Renders the version-mismatch layout for preview screenshots.</summary>
        public void SetPreviewUpdateMode()
        {
            _previewForceUpdateMode = true;
        }

        /// <summary>Renders the post-predownload-window layout for preview screenshots.</summary>
        public void SetPreviewPredownloadHidden()
        {
            _predownloadVisible = false;
            _updateBadge = true;
            _updateHint = "4.0.0 已正式开放  ·  点右侧「更新」完成增量应用";
        }

        /// <summary>Renders the predownload icon with the green complete tick.</summary>
        public void SetPreviewPredownloadComplete()
        {
            _predownloadVisible = true;
            _predownloadComplete = true;
        }

        public void SavePreview(string path, string selectedOverride)
        {
            _status = _manager.Inspect(true);
            if (!String.IsNullOrEmpty(selectedOverride))
            {
                _selected = Regions.Parse(selectedOverride);
                _autoFollowActive = false;
                _selectionInitialized = true;
            }
            else if (_status.IsReady)
            {
                _selected = Regions.Parse(_status.ActiveKey);
                _autoFollowActive = false;
                _selectionInitialized = true;
            }
            for (int i = 0; i < 2; i++) _selectAnim[i] = IndexOf(_selected) == i ? 1f : 0f;
            using (Bitmap bitmap = new Bitmap((int)BaseW, (int)BaseH, PixelFormat.Format32bppArgb))
            {
                using (Graphics graphics = Graphics.FromImage(bitmap))
                {
                    graphics.Clear(Palette.BgBottom);
                    RenderScene(graphics, 1.25);
                }
                bitmap.Save(path, ImageFormat.Png);
            }
        }
    }

    internal static class NativeMethods
    {
        [DllImport("user32.dll")]
        public static extern bool ReleaseCapture();

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        public static extern IntPtr SendMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll")]
        private static extern bool SetProcessDPIAware();

        public delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

        [DllImport("user32.dll")]
        public static extern bool EnumWindows(EnumWindowsProc callback, IntPtr lParam);

        [DllImport("user32.dll")]
        public static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint processId);

        [DllImport("user32.dll")]
        public static extern IntPtr GetWindow(IntPtr hWnd, uint cmd);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        public static extern int GetWindowTextLength(IntPtr hWnd);

        [DllImport("user32.dll")]
        public static extern int GetWindowLong(IntPtr hWnd, int index);

        [DllImport("user32.dll")]
        public static extern bool IsWindowVisible(IntPtr hWnd);

        [DllImport("user32.dll")]
        public static extern bool IsIconic(IntPtr hWnd);

        [DllImport("user32.dll")]
        public static extern bool ShowWindow(IntPtr hWnd, int cmd);

        [DllImport("user32.dll")]
        public static extern bool SetForegroundWindow(IntPtr hWnd);

        [DllImport("user32.dll")]
        public static extern void SwitchToThisWindow(IntPtr hWnd, bool altTab);

        public static void EnableDpiAwareness()
        {
            try { SetProcessDPIAware(); } catch { }
        }

    }

    internal static class Program
    {
        [STAThread]
        private static void Main(string[] args)
        {
            NativeMethods.EnableDpiAwareness();
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            if (args.Length >= 2 && args[0] == "--kill-game-elevated")
            {
                Environment.ExitCode = RunElevatedKillHelper(args[1]);
                return;
            }
            if (args.Length >= 2 && args[0] == "--preview")
            {
                try
                {
                    using (MainForm preview = new MainForm())
                    {
                        string selected = args.Length >= 3 ? args[2] : null;
                        if (args.Length >= 4 && args[3] == "no-predownload") preview.SetPreviewPredownloadHidden();
                        if (args.Length >= 4 && args[3] == "pre-complete") preview.SetPreviewPredownloadComplete();
                        if (args.Length >= 4 && args[3] == "update") preview.SetPreviewUpdateMode();
                        preview.SavePreview(args[1], selected);
                    }
                }
                catch (Exception ex)
                {
                    File.WriteAllText(args[1] + ".error.txt", ex.ToString());
                    Environment.ExitCode = 1;
                }
                return;
            }
            if (args.Length >= 2 && args[0] == "--gacha-preview-empty")
            {
                try { GachaForm.PreviewEmpty(args[1]); }
                catch (Exception ex) { File.WriteAllText(args[1] + ".error.txt", ex.ToString()); Environment.ExitCode = 1; }
                return;
            }
            if (args.Length >= 2 && args[0] == "--webdav-preview")
            {
                try { WebDavForm.Preview(args[1]); }
                catch (Exception ex) { File.WriteAllText(args[1] + ".error.txt", ex.ToString()); Environment.ExitCode = 1; }
                return;
            }
            if (args.Length >= 3 && args[0] == "--gacha-preview-mock")
            {
                try
                {
                    int previewFilter;
                    Int32.TryParse(args.Length >= 4 ? args[3] : "0", out previewFilter);
                    GachaForm.PreviewMock(args[1], args[2], previewFilter, args.Length >= 5 ? args[4] : null);
                }
                catch (Exception ex) { File.WriteAllText(args[1] + ".error.txt", ex.ToString()); Environment.ExitCode = 1; }
                return;
            }
            if (args.Length >= 2 && args[0] == "--account-preview")
            {
                try
                {
                    string appId = args.Length >= 3 ? args[2] : "50004";
                    bool live = args.Length < 4 || args[3] != "cached";
                    bool fetched = args.Length < 5 || args[4] != "cached";
                    AccountForm.Preview(args[1], appId, live, fetched);
                }
                catch (Exception ex) { File.WriteAllText(args[1] + ".error.txt", ex.ToString()); Environment.ExitCode = 1; }
                return;
            }
            if (args.Length >= 2 && args[0] == "--settings-preview")
            {
                try { SettingsForm.Preview(args[1]); }
                catch (Exception ex) { File.WriteAllText(args[1] + ".error.txt", ex.ToString()); Environment.ExitCode = 1; }
                return;
            }
            if (args.Length >= 2 && args[0] == "--predownload-preview")
            {
                try
                {
                    int percent = args.Length >= 3 ? int.Parse(args[2]) : 30;
                    PredownloadForm.Preview(args[1], percent);
                }
                catch (Exception ex) { File.WriteAllText(args[1] + ".error.txt", ex.ToString()); Environment.ExitCode = 1; }
                return;
            }
            if (args.Length >= 2 && args[0] == "--game-update-preview")
            {
                try
                {
                    int percent = args.Length >= 3 ? int.Parse(args[2]) : 2;
                    GameUpdateForm.Preview(args[1], percent);
                }
                catch (Exception ex) { File.WriteAllText(args[1] + ".error.txt", ex.ToString()); Environment.ExitCode = 1; }
                return;
            }
            if (args.Length >= 2 && args[0] == "--cleanup-preview")
            {
                try { TierCleanupForm.Preview(args[1]); }
                catch (Exception ex) { File.WriteAllText(args[1] + ".error.txt", ex.ToString()); Environment.ExitCode = 1; }
                return;
            }
            if (args.Length >= 2 && args[0] == "--dialog-preview")
            {
                try { ModernDialogForm.SavePreview(args[1], args.Length >= 3 ? args[2] : "question"); }
                catch (Exception ex) { File.WriteAllText(args[1] + ".error.txt", ex.ToString()); Environment.ExitCode = 1; }
                return;
            }
            if (args.Length >= 1 && args[0] == "--dialog-selftest")
            {
                try
                {
                    System.Windows.Forms.Timer auto = new System.Windows.Forms.Timer();
                    auto.Interval = 800;
                    auto.Tick += delegate(object sender, EventArgs e)
                    {
                        auto.Stop();
                        Form active = Form.ActiveForm;
                        if (active != null) active.DialogResult = DialogResult.No;
                    };
                    auto.Start();
                    DialogResult result = ModernMessageBox.Show(null,
                        "现代化弹窗自检：本窗口会自动关闭，用于验证显示、淡入与关闭流程。",
                        "现代化弹窗自检", MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2);
                    auto.Dispose();
                    Environment.ExitCode = result == DialogResult.No ? 0 : 1;
                }
                catch (Exception ex)
                {
                    File.WriteAllText(Path.Combine(Path.GetTempPath(), "wuwa-dialog-selftest.error.txt"), ex.ToString());
                    Environment.ExitCode = 2;
                }
                return;
            }
            if (!EnsureSingleInstance()) return;
            try
            {
                Application.Run(new MainForm());
            }
            catch (Exception ex)
            {
                try { new Manager(ManagerOptions.Defaults()).Log("FATAL UI: " + ex); } catch { }
                ModernMessageBox.Show("双服切换台遇到无法恢复的错误：\n\n" + ex.Message, "鸣潮 · 双服切换台", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        private static Mutex _singleInstanceMutex;

        // 主界面只允许运行一个实例：已存在时激活它的窗口并退出当前进程。
        private static bool EnsureSingleInstance()
        {
            bool createdNew;
            try
            {
                _singleInstanceMutex = new Mutex(true, @"Local\WuWaSwitch.SingleInstance.v1", out createdNew);
            }
            catch (UnauthorizedAccessException)
            {
                // 已有实例以更高权限运行，同样视为已存在
                createdNew = false;
                _singleInstanceMutex = null;
            }
            if (createdNew) return true;
            if (_singleInstanceMutex != null)
            {
                _singleInstanceMutex.Dispose();
                _singleInstanceMutex = null;
            }
            if (!ActivateRunningInstance())
            {
                try
                {
                    MessageBox.Show("双服切换台已经在运行中。", "鸣潮 · 双服切换台", MessageBoxButtons.OK, MessageBoxIcon.Information);
                }
                catch { }
            }
            return false;
        }

        private static bool ActivateRunningInstance()
        {
            try
            {
                int currentId = Process.GetCurrentProcess().Id;
                string name = Process.GetCurrentProcess().ProcessName;
                HashSet<int> targets = new HashSet<int>();
                foreach (Process p in Process.GetProcessesByName(name))
                {
                    using (p)
                    {
                        if (p.Id != currentId) targets.Add(p.Id);
                    }
                }
                if (targets.Count == 0) return false;
                IntPtr found = IntPtr.Zero;
                for (int attempt = 0; attempt < 15 && found == IntPtr.Zero; attempt++)
                {
                    IntPtr hidden = IntPtr.Zero;
                    NativeMethods.EnumWindows(delegate(IntPtr hWnd, IntPtr lParam)
                    {
                        uint pid;
                        NativeMethods.GetWindowThreadProcessId(hWnd, out pid);
                        if (!targets.Contains((int)pid)) return true;
                        if (NativeMethods.GetWindow(hWnd, 4) != IntPtr.Zero) return true;
                        if (NativeMethods.GetWindowTextLength(hWnd) == 0) return true;
                        // WS_EX_TOOLWINDOW：.NET 的 BroadcastEventWindow 等隐藏辅助窗口，不能拿去激活
                        if ((NativeMethods.GetWindowLong(hWnd, -20) & 0x80) != 0) return true;
                        if (NativeMethods.IsWindowVisible(hWnd)) { found = hWnd; return false; }
                        if (hidden == IntPtr.Zero) hidden = hWnd;
                        return true;
                    }, IntPtr.Zero);
                    if (found == IntPtr.Zero) found = hidden;
                    if (found == IntPtr.Zero) Thread.Sleep(200);
                }
                if (found == IntPtr.Zero) return false;
                if (NativeMethods.IsIconic(found)) NativeMethods.ShowWindow(found, 9);
                else NativeMethods.ShowWindow(found, 5);
                if (!NativeMethods.SetForegroundWindow(found)) NativeMethods.SwitchToThisWindow(found, true);
                return true;
            }
            catch { return false; }
        }

        private static int RunElevatedKillHelper(string resultFile)
        {
            try
            {
                Manager manager = new Manager(ManagerOptions.Defaults());
                KillGameResult result = manager.TerminateGameProcesses(0);
                string report = "管理员权限结果：gameClosed=" + result.GameClosed + "; stopped=" + result.Stopped +
                    "; remainingMain=" + String.Join(",", result.RemainingMain.ToArray()) +
                    "; remainingHelpers=" + String.Join(",", result.RemainingHelpers.ToArray()) +
                    "; errors=" + String.Join(" | ", result.Errors.ToArray());
                File.WriteAllText(resultFile, report);
                return result.GameClosed ? 0 : 2;
            }
            catch (Exception ex)
            {
                try { File.WriteAllText(resultFile, "管理员权限辅助进程错误：" + ex.Message); } catch { }
                return 1;
            }
        }
    }
}
