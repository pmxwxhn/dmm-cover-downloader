using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Text.RegularExpressions;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Storage.Pickers;
using WinRT.Interop;

namespace DmmCover;

internal static class DpiNative
{
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(IntPtr hwnd);

    public static double ScaleFor(IntPtr hwnd)
    {
        try
        {
            var dpi = GetDpiForWindow(hwnd);
            return dpi >= 96 ? dpi / 96.0 : 1.0;
        }
        catch { return 1.0; }
    }
}

public sealed class ResultItem
{
    public string Code { get; }
    public string Message { get; }
    public string Source { get; }
    public bool Ok { get; }
    public string Kind { get; }
    public int Seq { get; }
    public string Glyph => Ok ? "\uE73E" : "\uE783";
    public Brush StatusBrush { get; }
    public Brush KindBrush { get; }

    public ResultItem(DownloadResult r, int seq = 0)
    {
        Seq = seq;
        Code = r.Code;
        Message = r.Message;
        Source = r.Source;
        Ok = r.Ok;
        Kind = string.IsNullOrEmpty(r.Kind) ? "—" : r.Kind;
        StatusBrush = new SolidColorBrush(Ok
            ? Windows.UI.Color.FromArgb(255, 16, 185, 129)
            : Windows.UI.Color.FromArgb(255, 248, 113, 113));
        KindBrush = new SolidColorBrush(Kind == "横版"
            ? Windows.UI.Color.FromArgb(255, 99, 102, 241)
            : Kind == "竖版"
                ? Windows.UI.Color.FromArgb(255, 13, 148, 136)
                : Windows.UI.Color.FromArgb(255, 100, 116, 139));
    }
}

public sealed partial class MainWindow : Window
{
    private readonly ObservableCollection<ResultItem> _items = new();
    private readonly DispatcherQueue _dq;
    private CancellationTokenSource? _cts;
    private bool _running;
    private int _okCount;
    private int _failCount;
    private CoverType _coverType = CoverType.Landscape;

    private static Dictionary<string, TenhowEntry>? _tenhowMap;
    private static readonly object _mapLock = new();

    public MainWindow()
    {
        InitializeComponent();
        _dq = DispatcherQueue.GetForCurrentThread();
        Title = "DMM 封面下载器 2.0";

        try
        {
            // AppWindow.Resize 用物理像素：按当前窗口 DPI 换算，保证 1040×1000 逻辑尺寸不随缩放溢出屏幕
            var hwnd = WindowNative.GetWindowHandle(this);
            var scale = DpiNative.ScaleFor(hwnd);
            this.AppWindow.Resize(new Windows.Graphics.SizeInt32((int)(1040 * scale), (int)(1000 * scale)));
            this.AppWindow.SetIcon(Path.Combine(AppContext.BaseDirectory, "Assets", "app.ico"));

            var bar = this.AppWindow.TitleBar;
            bar.BackgroundColor = Windows.UI.Color.FromArgb(255, 10, 14, 28);
            bar.InactiveBackgroundColor = Windows.UI.Color.FromArgb(255, 10, 14, 28);
            bar.ButtonBackgroundColor = Windows.UI.Color.FromArgb(255, 10, 14, 28);
            bar.ButtonInactiveBackgroundColor = Windows.UI.Color.FromArgb(255, 10, 14, 28);
            bar.ButtonForegroundColor = Windows.UI.Color.FromArgb(255, 226, 232, 240);
            bar.ButtonInactiveForegroundColor = Windows.UI.Color.FromArgb(255, 148, 163, 184);
        }
        catch (Exception ex) { AppLog.Error("window init", ex); }

        try
        {
            if (Microsoft.UI.Composition.SystemBackdrops.MicaController.IsSupported())
            {
                SystemBackdrop = new MicaBackdrop();
            }
        }
        catch (Exception ex) { AppLog.Error("backdrop", ex); }

        var logoPath = Path.Combine(AppContext.BaseDirectory, "Assets", "app.png");
        if (File.Exists(logoPath))
            LogoImg.Source = new BitmapImage(new Uri(logoPath));

        TxtOutDir.Text = DefaultOutputDir();
        ResultsList.ItemsSource = _items;
        UpdateModeButtons();
        LblStats.Text = "成功 0 · 失败 0";
    }

    private static bool CanWriteDirectory(string dir)
    {
        try
        {
            Directory.CreateDirectory(dir);
            var probe = Path.Combine(dir, ".dmmcover_write_test_" + Environment.ProcessId);
            File.WriteAllText(probe, "ok");
            File.Delete(probe);
            return true;
        }
        catch { return false; }
    }

    private static string DefaultOutputDir()
    {
        // 便携程序优先写到程序目录下的「封面下载」：系统 图片\DMM封面 目录在部分机器上无写入权限。
        var local = Path.Combine(AppContext.BaseDirectory, "封面下载");
        if (CanWriteDirectory(local)) return local;
        var pictures = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "DMM封面");
        return CanWriteDirectory(pictures) ? pictures : local;
    }

    private static List<string> ExtractCodes(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return new();
        return Regex.Split(text.Trim(), @"[\s,;，；、|]+")
            .Where(s => s.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private void TxtCodes_TextChanged(object sender, TextChangedEventArgs e)
    {
        var codes = ExtractCodes(TxtCodes.Text);
        int valid = codes.Count(c => DmmCore.Parse(c) != null);
        LblCount.Text = $"已识别 {valid} 个番号";
    }

    private void BtnSample_Click(object sender, RoutedEventArgs e)
    {
        TxtCodes.Text = string.Join(Environment.NewLine,
            "IPX-811", "MUDR-275", "SONE-436", "DLDSS-552", "SAMA-375", "FC2-PPV-1234567");
        StatusText.Text = "已填入示例番号，点「开始下载」试试";
    }

    private void BtnClear_Click(object sender, RoutedEventArgs e)
    {
        TxtCodes.Text = string.Empty;
        StatusText.Text = "等待开始";
    }

    private void ModeButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement fe && fe.Tag is string tag &&
            Enum.TryParse<CoverType>(tag, true, out var t))
        {
            _coverType = t;
            UpdateModeButtons();
        }
    }

    private void UpdateModeButtons()
    {
        ApplyMode(BtnModeLandscape, CoverType.Landscape);
        ApplyMode(BtnModePortrait, CoverType.Portrait);
        ApplyMode(BtnModeBoth, CoverType.Both);
    }

    private void ApplyMode(Button btn, CoverType t)
    {
        bool sel = _coverType == t;
        btn.Background = (Brush)Application.Current.Resources[sel ? "ModeSelectedBrush" : "ModeIdleBrush"];
        btn.BorderBrush = (Brush)Application.Current.Resources[sel ? "ModeSelectedBorderBrush" : "ModeIdleBorderBrush"];
        btn.Foreground = new SolidColorBrush(sel
            ? Windows.UI.Color.FromArgb(255, 255, 255, 255)
            : Windows.UI.Color.FromArgb(255, 199, 212, 236));
    }

    private async void BtnPickDir_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var picker = new FolderPicker();
            InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(this));
            picker.FileTypeFilter.Add("*");
            var folder = await picker.PickSingleFolderAsync();
            if (folder != null) TxtOutDir.Text = folder.Path;
        }
        catch (Exception ex) { StatusText.Text = "选择目录失败：" + ex.Message; }
    }

    private async void BtnOpenDir_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var dir = TxtOutDir.Text.Trim();
            if (string.IsNullOrWhiteSpace(dir)) return;
            Directory.CreateDirectory(dir);
            try
            {
                var folder = await Windows.Storage.StorageFolder.GetFolderFromPathAsync(dir);
                if (await Windows.System.Launcher.LaunchFolderAsync(folder)) return;
            }
            catch (Exception ex) { AppLog.Error("LaunchFolder", ex); }
            // 不用 "explorer.exe" 起子进程：程序目录自带 .NET 运行时，某些机器上直接起 explorer.exe 会 0xc0000142。
            Process.Start(new ProcessStartInfo { FileName = dir, UseShellExecute = true });
        }
        catch (Exception ex) { StatusText.Text = "打开目录失败：" + ex.Message; }
    }

    private void BtnStop_Click(object sender, RoutedEventArgs e)
    {
        _cts?.Cancel();
        StatusText.Text = "正在停止…";
    }

    private async void BtnStart_Click(object sender, RoutedEventArgs e)
    {
        if (_running) return;

        // UI 线程先快照所有控件值，后台只用快照
        var codes = ExtractCodes(TxtCodes.Text);
        if (codes.Count == 0)
        {
            StatusText.Text = "请先输入至少一个番号";
            return;
        }

        var opt = new DownloadOptions
        {
            OutputDir = TxtOutDir.Text.Trim(),
            Overwrite = ChkOverwrite.IsChecked == true,
            Type = _coverType,
        };

        if (string.IsNullOrWhiteSpace(opt.OutputDir))
        {
            StatusText.Text = "请先选择保存目录";
            return;
        }

        try { Directory.CreateDirectory(opt.OutputDir); }
        catch (Exception ex)
        {
            StatusText.Text = "无法创建保存目录：" + ex.Message;
            return;
        }
        if (!CanWriteDirectory(opt.OutputDir))
        {
            StatusText.Text = "该保存目录无写入权限，请换一个目录（如程序目录下的 封面下载）";
            return;
        }

        _running = true;
        _cts = new CancellationTokenSource();
        _okCount = 0;
        _failCount = 0;
        _items.Clear();
        LblEmpty.Visibility = Visibility.Visible;
        LblResultCount.Text = "0 条";
        LblStats.Text = "成功 0 · 失败 0";
        BtnStart.IsEnabled = false;
        BtnStop.IsEnabled = true;
        Progress.Maximum = codes.Count;
        Progress.Value = 0;
        StatusText.Text = $"准备下载 {codes.Count} 个番号…";

        var token = _cts.Token;
        try
        {
            await Task.Run(() => RunBatchAsync(codes, opt, token));
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            AppLog.Error("RunBatch", ex);
            StatusText.Text = "出错：" + ex.Message;
        }
        finally
        {
            _running = false;
            BtnStart.IsEnabled = true;
            BtnStop.IsEnabled = false;
            bool canceled = _cts?.IsCancellationRequested == true;
            StatusText.Text = canceled
                ? $"已停止 · 成功 {_okCount} · 失败 {_failCount}"
                : $"完成 · 成功 {_okCount} · 失败 {_failCount}";
            _cts?.Dispose();
            _cts = null;
        }
    }

    private static Dictionary<string, TenhowEntry> GetTenhowMap()
    {
        lock (_mapLock)
        {
            if (_tenhowMap != null) return _tenhowMap;
            var path = Path.Combine(AppContext.BaseDirectory, "tenhow_map.json");
            _tenhowMap = DmmCore.LoadTenhowMap(path);
            return _tenhowMap;
        }
    }

    private async Task RunBatchAsync(List<string> codes, DownloadOptions opt, CancellationToken ct)
    {
        var map = GetTenhowMap();
        using var handler = new HttpClientHandler
        {
            UseProxy = true,
            AutomaticDecompression = DecompressionMethods.All,
        };
        using var http = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/120.0 Safari/537.36");

        using var sem = new SemaphoreSlim(4);
        int done = 0;
        var tasks = codes.Select(async (code, idx) =>
        {
            await sem.WaitAsync(ct);
            try
            {
                await Task.Delay(180, ct);
                ct.ThrowIfCancellationRequested();

                List<DownloadResult> rs;
                try { rs = await DmmCore.DownloadAsync(code, opt, http, map, ct); }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex)
                {
                    rs = new List<DownloadResult>
                    {
                        new(code, false, ex.GetBaseException().Message, "", null, "")
                    };
                }

                int d = Interlocked.Increment(ref done);
                foreach (var r in rs)
                {
                    if (r.Ok) Interlocked.Increment(ref _okCount);
                    else Interlocked.Increment(ref _failCount);
                }
                int o = _okCount, f = _failCount;

                _dq.TryEnqueue(() =>
                {
                    foreach (var r in rs)
                        _items.Add(new ResultItem(r, idx * 10 + (r.Kind == "横版" ? 0 : r.Kind == "竖版" ? 1 : 2)));
                    var ordered = _items.OrderBy(x => x.Seq).ToList();
                    for (int i = 0; i < ordered.Count; i++)
                    {
                        int cur = _items.IndexOf(ordered[i]);
                        if (cur != i) _items.Move(cur, i);
                    }
                    LblEmpty.Visibility = Visibility.Collapsed;
                    Progress.Value = d;
                    StatusText.Text = $"进行中 {d}/{codes.Count} · 成功 {o} · 失败 {f}";
                    LblStats.Text = $"成功 {o} · 失败 {f}";
                    LblResultCount.Text = $"{_items.Count} 条";
                });
            }
            finally
            {
                sem.Release();
            }
        }).ToList();

        await Task.WhenAll(tasks);
    }
}
