using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using Newtonsoft.Json;
using OxyPlot;
using OxyPlot.Axes;
using OxyPlot.Series;

namespace HttpMonitorApp
{
    public partial class MainWindow : Window
    {
        // ── Server state ──────────────────────────────────────────────────────
        private HttpListener?       _listener;
        private CancellationTokenSource? _cts;
        private DateTime            _serverStartTime;
        private System.Windows.Threading.DispatcherTimer _uptimeTimer = new();

        // ── Stats ─────────────────────────────────────────────────────────────
        private int  _getCount;
        private int  _postCount;
        private long _totalMs;
        private long _minMs = long.MaxValue;
        private long _maxMs;
        private readonly ConcurrentDictionary<string, string> _messages = new();

        // ── Logs (full list for filtering) ────────────────────────────────────
        private readonly List<LogEntry> _allLogs = new();
        private readonly object         _logLock  = new();

        // ── Timeline data ─────────────────────────────────────────────────────
        private readonly ConcurrentDictionary<string, int> _minuteData = new();
        private readonly ConcurrentDictionary<string, int> _hourData   = new();

        // ── HTTP client ───────────────────────────────────────────────────────
        private static readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(15) };

        // ═════════════════════════════════════════════════════════════════════
        public MainWindow()
        {
            InitializeComponent();
            InitCharts();

            _uptimeTimer.Interval = TimeSpan.FromSeconds(1);
            _uptimeTimer.Tick    += (_, _) => UpdateUptime();
        }

        // ── Chart initialisation ──────────────────────────────────────────────
        private void InitCharts()
        {
            ChartView.Model          = BuildPlotModel("Нагрузка (мин.)");
            ChartViewAnalytics.Model = BuildPlotModel("Запросов во времени");
        }

        private static PlotModel BuildPlotModel(string title)
        {
            var model = new PlotModel
            {
                Title           = title,
                Background      = OxyColor.FromArgb(0,   0,   0,   0),
                PlotAreaBackground = OxyColor.FromArgb(30, 30, 30, 50),
                TextColor       = OxyColor.FromRgb(148, 163, 184),
                TitleColor      = OxyColor.FromRgb(124, 106, 247),
                TitleFontSize   = 12,
            };
            model.Axes.Add(new CategoryAxis
            {
                Position    = AxisPosition.Bottom,
                TextColor   = OxyColor.FromRgb(148, 163, 184),
                AxislineColor = OxyColor.FromRgb(61,  61, 92),
                TicklineColor = OxyColor.FromRgb(61,  61, 92),
            });
            model.Axes.Add(new LinearAxis
            {
                Position    = AxisPosition.Left,
                Minimum     = 0,
                TextColor   = OxyColor.FromRgb(148, 163, 184),
                AxislineColor = OxyColor.FromRgb(61, 61, 92),
                TicklineColor = OxyColor.FromRgb(61, 61, 92),
                MajorGridlineStyle = LineStyle.Dot,
                MajorGridlineColor = OxyColor.FromArgb(60, 61, 61, 92),
            });
            return model;
        }

        // ═════════════════════════════════════════════════════════════════════
        //  SERVER
        // ═════════════════════════════════════════════════════════════════════

        private void BtnStartServer_Click(object sender, RoutedEventArgs e)
        {
            if (!int.TryParse(TxtPort.Text.Trim(), out int port) || port < 1 || port > 65535)
            {
                MessageBox.Show("Введите корректный порт (1–65535).", "Ошибка", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            try
            {
                _listener = new HttpListener();
                _listener.Prefixes.Add($"http://localhost:{port}/");
                _listener.Start();
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Не удалось запустить сервер:\n{ex.Message}\n\n" +
                                "Попробуйте запустить приложение от имени администратора.",
                                "Ошибка", MessageBoxButton.OK, MessageBoxImage.Error);
                return;
            }

            _cts             = new CancellationTokenSource();
            _serverStartTime = DateTime.Now;
            _uptimeTimer.Start();

            BtnStartServer.IsEnabled = false;
            BtnStopServer.IsEnabled  = true;
            TxtPort.IsEnabled        = false;
            StatusDot.Fill           = new System.Windows.Media.SolidColorBrush(
                                           (System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString("#4ADE80"));
            StatusText.Text          = $"Сервер запущен на порту {port}";

            AppendServerLog($"[START] HTTP-сервер запущен — http://localhost:{port}/", "start");

            Task.Run(() => AcceptLoopAsync(_cts.Token));
        }

        private async Task AcceptLoopAsync(CancellationToken ct)
        {
            while (!ct.IsCancellationRequested && (_listener?.IsListening ?? false))
            {
                try
                {
                    var ctx = await _listener!.GetContextAsync();
                    _ = Task.Run(() => HandleRequestAsync(ctx), ct);
                }
                catch (HttpListenerException) { break; }
                catch (ObjectDisposedException) { break; }
            }
        }

        private async Task HandleRequestAsync(HttpListenerContext ctx)
        {
            var sw  = Stopwatch.StartNew();
            var req = ctx.Request;
            var res = ctx.Response;
            int statusCode;

            string bodyText = string.Empty;
            using (var reader = new StreamReader(req.InputStream, req.ContentEncoding))
                bodyText = await reader.ReadToEndAsync();

            string method = req.HttpMethod.ToUpper();
            string url    = req.Url?.PathAndQuery ?? "/";

            try
            {
                if (method == "GET")
                {
                    Interlocked.Increment(ref _getCount);

                    var payload = JsonConvert.SerializeObject(new
                    {
                        status          = "running",
                        uptime          = (DateTime.Now - _serverStartTime).ToString(@"hh\:mm\:ss"),
                        getRequests     = _getCount,
                        postRequests    = _postCount,
                        totalRequests   = _getCount + _postCount,
                    });
                    statusCode = WriteJson(res, payload, 200);
                }
                else if (method == "POST")
                {
                    Interlocked.Increment(ref _postCount);

                    if (string.IsNullOrWhiteSpace(bodyText))
                    {
                        statusCode = WriteJson(res, "{\"error\":\"Empty body\"}", 400);
                    }
                    else
                    {
                        dynamic? data = JsonConvert.DeserializeObject(bodyText);
                        string   id   = Guid.NewGuid().ToString("N")[..8];
                        string   msg  = data?.message?.ToString() ?? "(no message)";
                        _messages[id] = msg;
                        statusCode    = WriteJson(res, JsonConvert.SerializeObject(new { id, message = msg, saved = true }), 201);
                    }
                }
                else
                {
                    statusCode = WriteJson(res, "{\"error\":\"Method not allowed\"}", 405);
                }
            }
            catch (Exception ex)
            {
                statusCode = WriteJson(res, $"{{\"error\":\"{ex.Message}\"}}", 500);
            }

            sw.Stop();
            long ms = sw.ElapsedMilliseconds;
            RecordMs(ms);

            string time    = DateTime.Now.ToString("HH:mm:ss");
            string minKey  = DateTime.Now.ToString("HH:mm");
            string hourKey = DateTime.Now.ToString("MM/dd HH:00");

            _minuteData.AddOrUpdate(minKey,  1, (_, v) => v + 1);
            _hourData.AddOrUpdate(hourKey,   1, (_, v) => v + 1);

            var entry = new LogEntry
            {
                Time       = time,
                Method     = method,
                Url        = url,
                StatusCode = statusCode,
                BodySnippet = bodyText.Length > 120 ? bodyText[..120] + "…" : bodyText,
                Ms          = ms,
                Headers     = FormatHeaders(req.Headers),
            };

            lock (_logLock) _allLogs.Add(entry);

            Dispatcher.BeginInvoke(() =>
            {
                RefreshServerLogView();
                UpdateStats();
                RefreshCharts();
            });
        }

        private static int WriteJson(HttpListenerResponse res, string json, int code)
        {
            res.StatusCode   = code;
            res.ContentType  = "application/json; charset=utf-8";
            byte[] buf       = Encoding.UTF8.GetBytes(json);
            res.ContentLength64 = buf.Length;
            res.OutputStream.Write(buf, 0, buf.Length);
            res.OutputStream.Close();
            return code;
        }

        private static string FormatHeaders(System.Collections.Specialized.NameValueCollection headers)
        {
            var sb = new StringBuilder();
            foreach (string key in headers) sb.Append($"{key}: {headers[key]}  ");
            return sb.ToString().TrimEnd();
        }

        private void RecordMs(long ms)
        {
            Interlocked.Add(ref _totalMs, ms);
            long oldMin = _minMs;
            while (ms < oldMin)
            {
                long prev = Interlocked.CompareExchange(ref _minMs, ms, oldMin);
                if (prev == oldMin) break;
                oldMin = prev;
            }
            long oldMax = _maxMs;
            while (ms > oldMax)
            {
                long prev = Interlocked.CompareExchange(ref _maxMs, ms, oldMax);
                if (prev == oldMax) break;
                oldMax = prev;
            }
        }

        private void BtnStopServer_Click(object sender, RoutedEventArgs e)
        {
            _cts?.Cancel();
            _listener?.Stop();
            _listener?.Close();
            _listener = null;
            _uptimeTimer.Stop();

            BtnStartServer.IsEnabled = true;
            BtnStopServer.IsEnabled  = false;
            TxtPort.IsEnabled        = true;
            StatusDot.Fill           = new System.Windows.Media.SolidColorBrush(
                                           (System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString("#F87171"));
            StatusText.Text          = "Сервер остановлен";
            TxtUptime.Text           = "—";

            AppendServerLog("[STOP] Сервер остановлен.", "stop");
        }

        // ── Logs / filtering ─────────────────────────────────────────────────

        private void RefreshServerLogView()
        {
            string filter = (CmbFilter.SelectedItem as ComboBoxItem)?.Content?.ToString() ?? "Все";
            List<LogEntry> filtered;
            lock (_logLock)
            {
                filtered = filter == "Все"
                    ? _allLogs.ToList()
                    : _allLogs.Where(l => l.Method == filter ||
                                         l.StatusCode.ToString() == filter).ToList();
            }

            var sb = new StringBuilder();
            foreach (var e in filtered)
            {
                sb.AppendLine($"[{e.Time}] {e.Method,-5} {e.Url,-30} → {e.StatusCode}  ({e.Ms} мс)");
                if (!string.IsNullOrEmpty(e.BodySnippet))
                    sb.AppendLine($"         Body: {e.BodySnippet}");
                sb.AppendLine($"         {e.Headers}");
                sb.AppendLine();
            }
            TxtServerLog.Text = sb.ToString();
            TxtServerLog.ScrollToEnd();
        }

        private void AppendServerLog(string text, string _)
        {
            Dispatcher.BeginInvoke(() =>
            {
                TxtServerLog.AppendText($"[{DateTime.Now:HH:mm:ss}] {text}\n");
                TxtServerLog.ScrollToEnd();
            });
        }

        private void CmbFilter_SelectionChanged(object sender, SelectionChangedEventArgs e) => RefreshServerLogView();

        private void BtnClearLogs_Click(object sender, RoutedEventArgs e)
        {
            lock (_logLock) _allLogs.Clear();
            TxtServerLog.Clear();
        }

        private void BtnSaveLogs_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                string path = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.Desktop), "logs.txt");
                List<LogEntry> copy;
                lock (_logLock) copy = _allLogs.ToList();

                var sb = new StringBuilder();
                sb.AppendLine($"=== HTTP Monitor Logs — {DateTime.Now} ===");
                sb.AppendLine();
                foreach (var l in copy)
                {
                    sb.AppendLine($"[{l.Time}] {l.Method} {l.Url} → {l.StatusCode} ({l.Ms} мс)");
                    if (!string.IsNullOrEmpty(l.BodySnippet))
                        sb.AppendLine($"  Body: {l.BodySnippet}");
                    sb.AppendLine($"  Headers: {l.Headers}");
                    sb.AppendLine();
                }
                File.WriteAllText(path, sb.ToString(), Encoding.UTF8);
                MessageBox.Show($"Логи сохранены:\n{path}", "Успех", MessageBoxButton.OK, MessageBoxImage.Information);
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Ошибка сохранения: {ex.Message}", "Ошибка");
            }
        }

        // ── Stats / uptime ───────────────────────────────────────────────────

        private void UpdateStats()
        {
            int total = _getCount + _postCount;
            TxtGetCount.Text  = _getCount.ToString();
            TxtPostCount.Text = _postCount.ToString();
            TxtAvgTime.Text   = total > 0 ? $"{_totalMs / total}" : "—";

            // Analytics tab
            TxtTotalReqs.Text    = total.ToString();
            TxtGetPostRatio.Text = $"{_getCount} / {_postCount}";
            TxtMinMaxTime.Text   = total > 0
                ? $"{_minMs} / {_maxMs}"
                : "— / —";

            // RPM: count entries in current minute
            string curMin = DateTime.Now.ToString("HH:mm");
            _minuteData.TryGetValue(curMin, out int rpm);
            TxtRpm.Text = rpm.ToString();
        }

        private void UpdateUptime()
        {
            var ts = DateTime.Now - _serverStartTime;
            TxtUptime.Text = ts.ToString(@"hh\:mm\:ss");
        }

        // ── Charts ───────────────────────────────────────────────────────────

        private void RefreshCharts()
        {
            RefreshChart(ChartView, _minuteData, 10);
            bool byMinutes = RbMinutes.IsChecked == true;
            RefreshChart(ChartViewAnalytics, byMinutes ? _minuteData : _hourData, 20);
        }

        private static void RefreshChart(OxyPlot.Wpf.PlotView view,
                                          ConcurrentDictionary<string, int> data,
                                          int maxBuckets)
        {
            var model = view.Model;
            model.Series.Clear();

            var pairs = data.OrderBy(k => k.Key).TakeLast(maxBuckets).ToList();
            var bar   = new BarSeries
            {
                FillColor       = OxyColor.FromRgb(124, 106, 247),
                StrokeColor     = OxyColor.FromRgb(167, 139, 250),
                StrokeThickness = 1,
            };
            foreach (var (_, v) in pairs) bar.Items.Add(new BarItem(v));

            var catAxis = model.Axes.OfType<CategoryAxis>().First();
            catAxis.Labels.Clear();
            foreach (var (k, _) in pairs) catAxis.Labels.Add(k);

            model.Series.Add(bar);
            model.InvalidatePlot(true);
        }

        private void TimeScale_Changed(object sender, RoutedEventArgs e) => RefreshCharts();

        // ═════════════════════════════════════════════════════════════════════
        //  CLIENT
        // ═════════════════════════════════════════════════════════════════════

        private void CmbMethod_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            bool isPost = (CmbMethod.SelectedItem as ComboBoxItem)?.Content?.ToString() == "POST";
            if (TxtBody != null) TxtBody.IsEnabled = isPost;
        }

        private async void BtnSendRequest_Click(object sender, RoutedEventArgs e)
        {
            string url    = TxtUrl.Text.Trim();
            string method = (CmbMethod.SelectedItem as ComboBoxItem)?.Content?.ToString() ?? "GET";

            if (string.IsNullOrEmpty(url))
            {
                MessageBox.Show("Введите URL.", "Ошибка"); return;
            }

            BtnSendRequest.IsEnabled = false;
            TxtResponse.Text         = "Отправка запроса…";
            TxtResponseStatus.Text   = "…";
            TxtResponseTime.Text     = "…";

            var sw = Stopwatch.StartNew();
            try
            {
                HttpResponseMessage resp;
                if (method == "GET")
                {
                    resp = await _http.GetAsync(url);
                }
                else
                {
                    var content = new StringContent(TxtBody.Text, Encoding.UTF8, "application/json");
                    resp = await _http.PostAsync(url, content);
                }
                sw.Stop();

                string body = await resp.Content.ReadAsStringAsync();
                // Pretty-print JSON if possible
                try
                {
                    var obj = JsonConvert.DeserializeObject(body);
                    body    = JsonConvert.SerializeObject(obj, Formatting.Indented);
                }
                catch { /* keep raw */ }

                TxtResponse.Text         = body;
                TxtResponseStatus.Text   = $"{(int)resp.StatusCode} {resp.ReasonPhrase}";
                TxtResponseTime.Text     = $"{sw.ElapsedMilliseconds} мс";
            }
            catch (Exception ex)
            {
                sw.Stop();
                TxtResponse.Text       = $"Ошибка: {ex.Message}";
                TxtResponseStatus.Text = "ERR";
                TxtResponseTime.Text   = $"{sw.ElapsedMilliseconds} мс";
            }
            finally
            {
                BtnSendRequest.IsEnabled = true;
            }
        }

        // ── Presets ───────────────────────────────────────────────────────────

        private void BtnPresetGet_Click(object sender, RoutedEventArgs e)
        {
            TxtUrl.Text  = "https://jsonplaceholder.typicode.com/posts";
            CmbMethod.SelectedIndex = 0;
        }

        private void BtnPresetUsers_Click(object sender, RoutedEventArgs e)
        {
            TxtUrl.Text  = "https://jsonplaceholder.typicode.com/users";
            CmbMethod.SelectedIndex = 0;
        }

        private void BtnPresetPost_Click(object sender, RoutedEventArgs e)
        {
            TxtUrl.Text             = $"http://localhost:{TxtPort.Text.Trim()}/";
            CmbMethod.SelectedIndex = 1;
            TxtBody.Text            = "{\n  \"message\": \"Тестовое сообщение\"\n}";
        }
    }

    // ── Log entry model ───────────────────────────────────────────────────────
    public class LogEntry
    {
        public string Time       { get; set; } = "";
        public string Method     { get; set; } = "";
        public string Url        { get; set; } = "";
        public int    StatusCode { get; set; }
        public string BodySnippet{ get; set; } = "";
        public long   Ms         { get; set; }
        public string Headers    { get; set; } = "";
    }
}
