using Microsoft.Win32;
using Newtonsoft.Json;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Markup;

namespace ClientAuto
{
    /// <summary>
    /// Interaction logic for MainWindow.xaml
    /// </summary>
    public partial class MainWindow : Window
    {
        private const string StartupKey = "SOFTWARE\\Microsoft\\Windows\\CurrentVersion\\Run";
        private const string AppName = "TcpClientWpf";

        private static readonly string ApplicationDirectory =
            AppDomain.CurrentDomain.BaseDirectory;

        private static readonly string ConfigFilePath =
            Path.Combine(ApplicationDirectory, "config.json");

        private static readonly string DataFilePath =
            Path.Combine(ApplicationDirectory, "data.txt");

        private static readonly string CobasQcLogDirectory = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "ClientAuto", "Logs");

        private FileSystemWatcher _fileWatcher;
        private FileSystemWatcher _cobasWatcher;
        private CancellationTokenSource _stagoCancellation;
        private readonly Dictionary<string, long> _fileReadPossitions = new Dictionary<string, long>();

        private AppConfig _config;
        private AppConfig _activeMonitorConfig;
        private bool _monitoringInitialized;

        // Add these fields to the class (near other FileSystemWatcher fields)
        private FileSystemWatcher _rootWatcher;
        private FileSystemWatcher _dayWatcher;

        private string _currentDayFolderPath;
        private string _cobasLogDirectoryPath;
        private string _cobasLogFilePath;
        private long _cobasReadPosition;
        private string _cobasPendingContent = string.Empty;

        private readonly object _cobasReadLock = new object();

        // New fields for Alinity QC file watching
        private FileSystemWatcher _alinityQcWatcher;
        private FileSystemWatcher _alinityRootWatcher;
        private FileSystemWatcher _alinityFileWatcher;

        private string _alinityLogDirectoryPath;
        private string _alinityQcFilePath;

        private long _alinityReadPosition;
        private string _alinityPendingContent = string.Empty;

        private readonly object _alinityReadLock = new object();

        public MainWindow()
        {
            InitializeComponent();
            AnalyzerComboBox.ItemsSource = Enum.GetValues(typeof(Analyzer));

            // Mặc định luôn khởi động cùng Windows
            chkStartup.IsChecked = true;

            LoadConfig();
        }

        private void Window_Loaded(object sender, RoutedEventArgs e)
        {
            if (_config == null || _monitoringInitialized)
            {
                return;
            }

            _monitoringInitialized = true;
            Analyzer analyzer = _config.GetSelectedAnalyzer();
            string directory = _config.GetAnalyzerDirectory(analyzer);
            Title = $"Client Auto - {analyzer}";

            if (string.IsNullOrWhiteSpace(directory) ||
                (analyzer != Analyzer.StagoCompact && !Directory.Exists(directory)))
            {
                StatusTextBlock.Text = $"Thư mục log của {analyzer} chưa được cấu hình hoặc không tồn tại.";
                LogActivity(StatusTextBlock.Text);
                return;
            }

            _activeMonitorConfig = _config;
            DirectoryTextBox.Text = directory;
            switch (analyzer)
            {
                case Analyzer.Alinity:
                    StartAlinityQcWatcher(directory);
                    break;
                case Analyzer.Cobas:
                    StartCobasWatcher(directory);
                    break;
                case Analyzer.StagoCompact:
                    FilterTextBox.Text = string.IsNullOrWhiteSpace(_config.StagoFileNamePattern)
                        ? StagoQcMonitor.DefaultFileNamePattern
                        : _config.StagoFileNamePattern;
                    StartStagoMonitor(directory);
                    break;
            }
        }

        private void StartStagoMonitor(string directoryPath)
        {
            if (_stagoCancellation != null)
            {
                return;
            }

            try
            {
                var monitor = new StagoQcMonitor(
                    directoryPath.Trim(), _config.StagoFileNamePattern, UpdateStagoStatus,
                    LogActivity, SendStagoQc);
                _stagoCancellation = new CancellationTokenSource();
                CancellationTokenSource cancellation = _stagoCancellation;
                Task.Run(() => monitor.RunAsync(cancellation.Token));
            }
            catch (ArgumentException ex)
            {
                LogActivity($"Cấu hình StagoCompact không hợp lệ: {ex.Message}");
            }
        }

        private void UpdateStagoStatus(string message)
        {
            Dispatcher.BeginInvoke(new Action(() =>
            {
                StatusTextBlock.Text = message;
            }));
        }

        private void SendStagoQc(string message)
        {
            AppConfig config = _activeMonitorConfig;
            using (var client = new TcpClient())
            {
                Task connect = client.ConnectAsync(config.ServerIP, config.Port);
                if (!connect.Wait(TimeSpan.FromSeconds(3)))
                {
                    throw new IOException("Hết thời gian kết nối server.");
                }

                client.SendTimeout = 3000;
                byte[] bytes = Encoding.ASCII.GetBytes(message);
                client.GetStream().Write(bytes, 0, bytes.Length);
            }
        }

        // Watch the fixed root directory for creation of daily folders
        private void StartRootWatcher(string rootPath)
        {
            _rootWatcher?.Dispose();

            _rootWatcher = new FileSystemWatcher
            {
                Path = rootPath,
                Filter = "*",
                NotifyFilter = NotifyFilters.DirectoryName,
                IncludeSubdirectories = false
            };

            //_rootWatcher.Created += (s, e) =>
            //{
            //    // FileSystemWatcher raises Created for files and directories; ensure it's a directory
            //    if (Directory.Exists(e.FullPath))
            //    {
            //        Dispatcher.Invoke(() =>
            //        {
            //            LogActivity($"Thư mục ngày được tạo: {e.Name}");
            //            StatusTextBlock.Text = $"Phát hiện thư mục ngày: {e.Name}";
            //            StartDayWatcher(e.FullPath);
            //        });
            //    }
            //};

            //_rootWatcher.EnableRaisingEvents = true;
            LogActivity($"Bắt đầu theo dõi thư mục gốc: {rootPath}");
        }

        // Start watching a specific day's folder for new .xml result files
        //private void StartDayWatcher(string dayFolderPath)
        //{
        //    _dayWatcher?.Dispose();

        //    _currentDayFolderPath = dayFolderPath;

        //    _dayWatcher = new FileSystemWatcher
        //    {
        //        Path = dayFolderPath,
        //        Filter = "*.xml",
        //        NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite,
        //        IncludeSubdirectories = false
        //    };

        //    // Chỉ xử lý file XML được tạo mới
        //    _dayWatcher.Created += (sender, e) =>
        //    {
        //        Task.Run(() => ReadAndProcessXmlWithRetry(e.FullPath));
        //    };

        //    _dayWatcher.EnableRaisingEvents = true;

        //    StatusTextBlock.Text =
        //        $"Đang theo dõi thư mục ngày: {dayFolderPath}";

        //    LogActivity(
        //        $"Bắt đầu theo dõi file XML mới trong thư mục: {dayFolderPath}");
        //}

        //private void ReadExistingXmlFiles()
        //{
        //    if (string.IsNullOrWhiteSpace(_currentDayFolderPath))
        //    {
        //        LogActivity("Chưa có thư mục ngày để đọc.");
        //        return;
        //    }

        //    if (!Directory.Exists(_currentDayFolderPath))
        //    {
        //        LogActivity(
        //            $"Thư mục không tồn tại: {_currentDayFolderPath}");
        //        return;
        //    }

        //    try
        //    {
        //        string[] files = Directory
        //            .EnumerateFiles(_currentDayFolderPath, "*.xml")
        //            .ToArray();

        //        if (files.Length == 0)
        //        {
        //            LogActivity(
        //                $"Không có file XML trong thư mục: {_currentDayFolderPath}");
        //            return;
        //        }

        //        LogActivity(
        //            $"Bắt đầu đọc {files.Length} file XML có sẵn.");

        //        foreach (string filePath in files)
        //        {
        //            Task.Run(() => ReadAndProcessXmlWithRetry(filePath));
        //        }
        //    }
        //    catch (Exception ex)
        //    {
        //        LogActivity(
        //            $"Lỗi khi đọc các file XML có sẵn: {ex.Message}");
        //    }
        //}

        // Read file with a short retry loop (handle partial writes) and then process content
        //private void ReadAndProcessXmlWithRetry(string filePath)
        //{
        //    const int maxAttempts = 10;
        //    for (int attempt = 0; attempt < maxAttempts; attempt++)
        //    {
        //        try
        //        {
        //            if (!File.Exists(filePath)) return;

        //            string xmlContent;
        //            using (var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
        //            using (var sr = new StreamReader(fs, Encoding.UTF8))
        //            {
        //                xmlContent = sr.ReadToEnd();
        //            }

        //            if (string.IsNullOrWhiteSpace(xmlContent))
        //                throw new IOException("Empty content read");

        //            ProcessXmlContent(filePath, xmlContent);
        //            return;
        //        }
        //        catch (IOException)
        //        {
        //            // wait a bit for writer to finish
        //            Task.Delay(300).Wait();
        //        }
        //        catch (Exception ex)
        //        {
        //            LogActivity($"Lỗi đọc file '{filePath}': {ex.Message}");
        //            return;
        //        }
        //    }

        //    LogActivity($"Không thể đọc file sau {maxAttempts} lần: {filePath}");
        //}

      
        // Update ProcessXmlContent to use the new extractor (call this version instead of earlier IGE-specific logic)
        //private void ProcessXmlContent(string filePath, string xmlContent)
        //{
        //    try
        //    {
        //        var doc = System.Xml.Linq.XDocument.Parse(xmlContent);

        //        if (!IsQcResult(doc, out string testName))
        //        {
        //            LogActivity(
        //                $"File không phải QC: {Path.GetFileName(filePath)} — bỏ qua.");
        //            return;
        //        }

        //        LogActivity(
        //            $"File QC phát hiện: {Path.GetFileName(filePath)} — gửi về server...");

        //        if (SendXmlToServer(xmlContent))
        //        {
        //            string displayName = string.IsNullOrWhiteSpace(testName)
        //                ? "Không xác định tên xét nghiệm"
        //                : testName;

        //            LogActivity($"Gửi QC thành công: {displayName}");
        //        }
        //        else
        //        {
        //            LogActivity(
        //                $"Gửi QC thất bại: {Path.GetFileName(filePath)}");
        //        }
        //    }
        //    catch (Exception ex)
        //    {
        //        LogActivity(
        //            $"Lỗi phân tích XML '{filePath}': {ex.Message}");
        //    }
        //}

        //// Heuristic to detect QC result — adjusted to also extract testName for a given testIdentifier (e.g., "IGE")
        //private bool IsQcResult(System.Xml.Linq.XDocument doc, out string detectedTestName)
        //{
        //    detectedTestName = null;

        //    if (doc?.Root == null)
        //    {
        //        return false;
        //    }

        //    try
        //    {
        //        var specimenIdentifiers = doc.Descendants()
        //            .Where(element =>
        //                string.Equals(
        //                    element.Name.LocalName,
        //                    "specimenIdentifier",
        //                    StringComparison.OrdinalIgnoreCase))
        //            .Select(element => element.Value?.Trim())
        //            .Where(value => !string.IsNullOrWhiteSpace(value));

        //        // File QC khi specimenIdentifier có chứa ký tự C
        //        bool isQc = specimenIdentifiers.Any(specimenIdentifier =>
        //            specimenIdentifier.StartsWith(
        //                "C",
        //                StringComparison.OrdinalIgnoreCase));

        //        if (!isQc)
        //        {
        //            return false;
        //        }

        //        detectedTestName = string.Join(
        //            ", ",
        //            doc.Descendants()
        //                .Where(element =>
        //                    string.Equals(
        //                        element.Name.LocalName,
        //                        "testName",
        //                        StringComparison.OrdinalIgnoreCase))
        //                .Select(element => element.Value?.Trim())
        //                .Where(value => !string.IsNullOrWhiteSpace(value))
        //                .Distinct());

        //        return true;
        //    }
        //    catch
        //    {
        //        detectedTestName = null;
        //        return false;
        //    }
        //}

        //// Simple TCP send — adapt framing/protocol to server requirements
        //private bool SendXmlToServer(string xmlContent)
        //{
        //    try
        //    {
        //        using (var client = new TcpClient())
        //        {
        //            client.Connect(_config.ServerIP, _config.Port);

        //            using (var networkStream = client.GetStream())
        //            {
        //                var bytes = Encoding.UTF8.GetBytes(xmlContent);
        //                networkStream.Write(bytes, 0, bytes.Length);
        //                networkStream.Flush();
        //            }
        //        }

        //        return true;
        //    }
        //    catch (Exception ex)
        //    {
        //        LogActivity($"Lỗi gửi dữ liệu đến server: {ex.Message}");
        //        return false;
        //    }
        //}

        private void LoadFileQC()
        {
            try
            {
                if (!Directory.Exists(_config.DirectoryPath))
                {
                    MessageBox.Show($"Thư mục '{_config.DirectoryPath}' không tồn tại.", "Error", MessageBoxButton.OK, MessageBoxImage.Error);
                    return;
                }
                DirectoryTextBox.Text = _config.DirectoryPath;
                FilterTextBox.Text = _config.FileName;
                // Bắt đầu theo dõi file cố định
                StartWatching(_config.DirectoryPath, _config.FileName);
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Lỗi khi đọc tệp cấu hình: {ex.Message}", "Error", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }
        private void LoadConfig()
        {
            try
            {
                if (!File.Exists(ConfigFilePath))
                {
                    var defaultConfig = new AppConfig
                    {
                        ServerIP = "10.10.52.48",
                        Port = 8000
                    };

                    string json = JsonConvert.SerializeObject(
                        defaultConfig,
                        Newtonsoft.Json.Formatting.Indented);

                    File.WriteAllText(ConfigFilePath, json);
                }

                string configJson = File.ReadAllText(ConfigFilePath);

                _config = JsonConvert.DeserializeObject<AppConfig>(configJson);

                if (_config == null)
                {
                    throw new InvalidOperationException(
                        "Nội dung config.json không hợp lệ.");
                }

                txtIpAddress.Text = _config.ServerIP;
                txtPort.Text = _config.Port.ToString();
                AnalyzerComboBox.SelectedItem = _config.GetSelectedAnalyzer();
            }
            catch (Exception ex)
            {
                MessageBox.Show(
                    $"Lỗi khi đọc file cấu hình:\n" +
                    $"{ConfigFilePath}\n\n" +
                    $"{ex.Message}",
                    "Error",
                    MessageBoxButton.OK,
                    MessageBoxImage.Error);
            }
        }

        private void AnalyzerComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (AnalyzerComboBox.SelectedItem is Analyzer analyzer)
            {
                AnalyzerDirectoryTextBox.Text = _config?.GetAnalyzerDirectory(analyzer) ?? string.Empty;
            }
        }

        private void StartWatching(string directoryPath, string fileFilter)
        {
            // Stop any existing watcher
            _fileWatcher?.Dispose();

            _fileWatcher = new FileSystemWatcher
            {
                Path = directoryPath,
                Filter = fileFilter,
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite
            };

            _fileWatcher.Created += OnFileCreated;
            _fileWatcher.Changed += OnFileChanged;
            _fileWatcher.EnableRaisingEvents = true;

            StatusTextBlock.Text = $"Watching '{directoryPath}' for '{fileFilter}' changes...";
            // Đặt vị trí đọc là cuối file nếu file đã tồn tại
            string filePath = Path.Combine(directoryPath, fileFilter);
            if (File.Exists(filePath) && !_fileReadPossitions.ContainsKey(filePath))
            {
                _fileReadPossitions[filePath] = GetFileEndPosition(filePath);
            }
        }
        private void OnFileCreated(object sender, FileSystemEventArgs e)
        {
            Dispatcher.Invoke(() =>
            {
                LogActivity($"File created: {e.FullPath}");

                if (!_fileReadPossitions.ContainsKey(e.FullPath))
                {
                    _fileReadPossitions[e.FullPath] = 0;
                }
            });
        }
        //AU5800
        //private void OnFileChanged(object sender, FileSystemEventArgs e)
        //{
        //    Dispatcher.Invoke(() =>
        //    {
        //        try
        //        {
        //            if (File.Exists(e.FullPath))
        //            {
        //                // Lấy vị trí đọc cuối cùng hoặc mặc định là vị trí cuối file
        //                long lastReadPosition = _fileReadPossitions.ContainsKey(e.FullPath)
        //                    ? _fileReadPossitions[e.FullPath]
        //                    : GetFileEndPosition(e.FullPath);

        //                // Đọc nội dung mới
        //                using (FileStream fs = new FileStream(e.FullPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
        //                {
        //                    fs.Seek(lastReadPosition, SeekOrigin.Begin);
        //                    using (StreamReader reader = new StreamReader(fs, Encoding.UTF8))
        //                    {
        //                        string newContent = reader.ReadToEnd();

        //                        if (!string.IsNullOrEmpty(newContent))
        //                        {
        //                            var lines = newContent.Split(new[] { "\r\n", "\n" }, StringSplitOptions.RemoveEmptyEntries);
        //                            foreach (var line in lines)
        //                            {
        //                                var index = line.LastIndexOf('|');
        //                                if (index == -1) continue;

        //                                var data = line.Substring(index + 1);

        //                                if (data.StartsWith("\u0002DQ") || data.StartsWith("\u0002DA"))
        //                                {
        //                                    ProcessDQData(data); // Thực hiện xử lý dữ liệu DQ
        //                                }
        //                            }
        //                        }
        //                        // Cập nhật vị trí đọc
        //                        _fileReadPossitions[e.FullPath] = fs.Position;
        //                    }
        //                }
        //            }
        //        }
        //        catch (IOException ex)
        //        {
        //            LogActivity($"Error reading file: {ex.Message}");
        //        }
        //    });
        //}

        //for Stago Analyzer
        private void OnFileChanged(object sender, FileSystemEventArgs e)
        {
            Dispatcher.Invoke(() =>
            {
                try
                {
                    if (File.Exists(e.FullPath))
                    {
                        // Lấy vị trí đọc cuối cùng hoặc mặc định là vị trí cuối file
                        long lastReadPosition = _fileReadPossitions.ContainsKey(e.FullPath)
                            ? _fileReadPossitions[e.FullPath]
                            : GetFileEndPosition(e.FullPath);

                        // Đọc nội dung mới
                        using (FileStream fs = new FileStream(e.FullPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                        {
                            fs.Seek(lastReadPosition, SeekOrigin.Begin);
                            using (StreamReader reader = new StreamReader(fs))
                            {
                                string newContent = reader.ReadToEnd();

                                if (!string.IsNullOrEmpty(newContent))
                                {
                                    HandleLogData(newContent);
                                }
                                // Cập nhật vị trí đọc
                                _fileReadPossitions[e.FullPath] = fs.Position;
                            }
                        }
                    }
                }
                catch (IOException ex)
                {
                    LogActivity($"Error reading file: {ex.Message}");
                }
            });
        }


        //for SYSMEX Urine Analyzer
        //private void OnFileChanged(object sender, FileSystemEventArgs e)
        //{

        //    Dispatcher.Invoke(() =>
        //    {
        //        try
        //        {
        //            if (File.Exists(e.FullPath))
        //            {
        //                long lastReadPosition = _fileReadPossitions.ContainsKey(e.FullPath)
        //                    ? _fileReadPossitions[e.FullPath]
        //                    : GetFileEndPosition(e.FullPath);

        //                using (FileStream fs = new FileStream(e.FullPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
        //                {
        //                    fs.Seek(lastReadPosition, SeekOrigin.Begin);
        //                    using (StreamReader reader = new StreamReader(fs))
        //                    {
        //                        string newContent = reader.ReadToEnd();

        //                        if (!string.IsNullOrEmpty(newContent))
        //                        {

        //                            // Regex để tách các đoạn log theo prefix timestamp
        //                            var splitRegex = new Regex(@"(?=\d{4}-\d{2}-\d{2} \d{2}:\d{2}:\d{2},\d{3} \[\d+\] INFO\s+TcpServer\.AsynchronousSocketListener)", RegexOptions.Compiled);
        //                            var segments = splitRegex.Split(newContent);

        //                            foreach (var segment in segments)
        //                            {
        //                                string trimmed = segment.Trim();
        //                                if (string.IsNullOrEmpty(trimmed)) continue;

        //                                // Loại bỏ prefix log nếu có
        //                                string data = logPrefixRegex.Replace(trimmed, string.Empty);

        //                                // Chỉ xử lý nếu đoạn > 160 ký tự
        //                                if (data.Length > 160)
        //                                {
        //                                    if (data.StartsWith("\u0005\u0002\u00021H|"))
        //                                    {
        //                                        // Kiểm tra dòng 3O có chứa QC-UCC2405L
        //                                        var lines = data.Split(new[] { "\r\n", "\n" }, StringSplitOptions.None);
        //                                        bool found = false;
        //                                        foreach (var line in lines)
        //                                        {
        //                                            if (line.StartsWith("\u0002\u00023O") && line.Contains("QC-"))
        //                                            {
        //                                                found = true;
        //                                                break;
        //                                            }
        //                                        }
        //                                        if (found)
        //                                        {
        //                                            ProcessDQData(data);
        //                                        }
        //                                    }
        //                                }
        //                            }
        //                        }
        //                        // Cập nhật vị trí đọc
        //                        _fileReadPossitions[e.FullPath] = fs.Position;
        //                    }
        //                }
        //            }
        //        }
        //        catch (IOException ex)
        //        {
        //            LogActivity($"Error reading file: {ex.Message}");
        //        }
        //    });
        //}

        // Regex để loại bỏ prefix log
        private static readonly Regex logPrefixRegex = new Regex(@"^\d{4}-\d{2}-\d{2} \d{2}:\d{2}:\d{2},\d{3} \[\d+\] INFO\s+TcpServer\.AsynchronousSocketListener\s*", RegexOptions.Compiled);


        /// <summary>
        /// Đọc toàn bộ nội dung của file và xử lý.
        /// </summary>
        /// <param name="filePath">Đường dẫn tới file.</param>
        private void ReadEntireFile()
        {
            string filePath = Path.Combine(DirectoryTextBox.Text, FilterTextBox.Text);
            try
            {
                if (File.Exists(filePath))
                {
                    using (FileStream fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                    {
                        using (StreamReader reader = new StreamReader(fs))
                        {
                            string content = reader.ReadToEnd();

                            if (!string.IsNullOrEmpty(content))
                            {
                                var lines = content.Split(new[] { "\r\n", "\n" }, StringSplitOptions.RemoveEmptyEntries);
                                foreach (var line in lines)
                                {
                                    var index = line.LastIndexOf('|');
                                    if (index == -1) continue;

                                    var data = line.Substring(index + 1);

                                    if (data.StartsWith("\u0002DQ") || data.StartsWith("\u0002DA"))
                                    {
                                        ProcessDQData(data); // Thực hiện xử lý dữ liệu DQ
                                    }
                                }
                            }

                            // Cập nhật vị trí đọc để tránh xử lý lại trong OnFileChanged
                            _fileReadPossitions[filePath] = fs.Length;
                        }
                    }
                }
                else
                {
                    LogActivity($"File not found: {filePath}");
                }
            }
            catch (IOException ex)
            {
                LogActivity($"Error reading entire file: {ex.Message}");
            }
        }

        /// <summary>
        /// Lấy vị trí cuối cùng của file.
        /// </summary>
        /// <param name="filePath">Đường dẫn tới file.</param>
        /// <returns>Vị trí cuối cùng trong file.</returns>
        private long GetFileEndPosition(string filePath)
        {
            try
            {
                using (FileStream fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                {
                    return fs.Length; // Lấy độ dài của file, tức vị trí cuối
                }
            }
            catch (IOException ex)
            {
                LogActivity($"Error getting file length: {ex.Message}");
                return 0; // Nếu không thể đọc file, trả về 0
            }
        }

        private void ProcessDQData(string data)
        {
            // Hiển thị log cho dữ liệu bắt đầu với "DQ"
            LogActivity($"New data: {data}");
            //Send data to Server
            SendData(data);
        }

        private void HandleLogData(string rawData)
        {
            // 1. Tìm vị trí "1H|"
            int startIdx = rawData.IndexOf("1H|");
            if (startIdx == -1)
                return; // Không đúng định dạng

            string dataSection = rawData.Substring(startIdx);

            // 2. Tách thành từng dòng, loại bỏ mọi ký tự điều khiển đầu dòng
            var lines = dataSection
                .Split(new[] { '\u0003' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(line => {
                    int i = 0;
                    while (i < line.Length && line[i] < 0x20) i++;
                    return line.Substring(i);
                })
                .ToArray();

            // 3. Kiểm tra từng dòng 3O
            foreach (var line in lines)
            {
                // Nếu có ký tự \u0002 trong dòng, chỉ lấy phần sau cùng
                string cleanLine = line;
                int stxIdx = cleanLine.LastIndexOf('\u0002');
                if (stxIdx != -1 && stxIdx < cleanLine.Length - 1)
                    cleanLine = cleanLine.Substring(stxIdx + 1);

                if (cleanLine.StartsWith("3O") && (cleanLine.Contains("11326") || cleanLine.Contains("12046")))
                {
                    // Nếu thỏa mãn, thực hiện xử lý toàn bộ dataSection
                    ProcessDQData(dataSection);
                    break; // Chỉ cần xử lý 1 lần nếu có
                }
            }
        }
        // Marshal UI updates safely
        private void LogActivity(string message)
        {
            if (Dispatcher.CheckAccess())
            {
                ActivityLogTextBox.AppendText($"{DateTime.Now}: {message}\n");
                ActivityLogTextBox.ScrollToEnd();
            }
            else
            {
                Dispatcher.BeginInvoke(new Action(() => LogActivity(message)));
            }
        }

        protected override void OnClosed(EventArgs e)
        {
            _stagoCancellation?.Cancel();
            _alinityFileWatcher?.Dispose();
    _alinityRootWatcher?.Dispose();

    _cobasWatcher?.Dispose();
    _rootWatcher?.Dispose();
    _dayWatcher?.Dispose();
    _fileWatcher?.Dispose();

    base.OnClosed(e);
}

        private void BtnSend_Click(object sender, RoutedEventArgs e)
        {
            SendDataWithNotifi(txtData.Text);
            btnClear.Focus();
        }

        private void SendData(string dataSend)
        {
            try
            {
                using (TcpClient client = new TcpClient(txtIpAddress.Text, int.Parse(txtPort.Text)))
                {
                    byte[] data = Encoding.ASCII.GetBytes(dataSend);
                    using (NetworkStream stream = client.GetStream())
                    {
                        stream.Write(data, 0, data.Length);
                        //MessageBox.Show("Data sent successfully!");
                    } // The NetworkStream is closed here
                } // The TcpClient is closed here
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Error: {ex.Message}");
            }
        }
        private void SendDataWithNotifi(string dataSend)
        {
            try
            {
                using (TcpClient client = new TcpClient(txtIpAddress.Text, int.Parse(txtPort.Text)))
                {
                    byte[] data = Encoding.ASCII.GetBytes(dataSend);
                    using (NetworkStream stream = client.GetStream())
                    {
                        stream.Write(data, 0, data.Length);
                        MessageBox.Show("Data sent successfully!");
                    } // The NetworkStream is closed here
                } // The TcpClient is closed here
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Error: {ex.Message}");
            }
        }

        private void btnClear_Click(object sender, RoutedEventArgs e)
        {
            txtData.Clear();
        }

        private void BtnClear_Click(object sender, RoutedEventArgs e)
        {
            txtData.Clear();
        }
        private void ChkStartup_Checked(object sender, RoutedEventArgs e)
        {
            SetStartup(true);
        }

        private void ChkReadFile_Checked(object sender, RoutedEventArgs e)
        {
            LoadFileQC();
        }


        private void ChkStartup_Unchecked(object sender, RoutedEventArgs e)
        {
            SetStartup(false);
        }

        private void SetStartup(bool enable)
        {
            try
            {
                const string startupKeyPath =
                    @"SOFTWARE\Microsoft\Windows\CurrentVersion\Run";

                const string applicationName = "TCP Client";

                string applicationPath =
                    Process.GetCurrentProcess().MainModule.FileName;

                using (RegistryKey registryKey =
                       Registry.CurrentUser.OpenSubKey(startupKeyPath, true))
                {
                    if (registryKey == null)
                    {
                        throw new InvalidOperationException(
                            "Không thể mở Registry Startup.");
                    }

                    if (enable)
                    {
                        registryKey.SetValue(
                            applicationName,
                            $"\"{applicationPath}\"");
                    }
                    else
                    {
                        registryKey.DeleteValue(applicationName, false);
                    }
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show(
                    $"Lỗi cấu hình khởi động cùng Windows: {ex.Message}",
                    "Error",
                    MessageBoxButton.OK,
                    MessageBoxImage.Error);
            }
        }
      
        private void BtnSaveConfig_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(txtIpAddress.Text))
                {
                    MessageBox.Show("IP Address cannot be empty.");
                    return;
                }

                if (!int.TryParse(txtPort.Text, out int port) ||
                    port <= 0 ||
                    port > 65535)
                {
                    MessageBox.Show("Invalid Port number.");
                    return;
                }

                if (!(AnalyzerComboBox.SelectedItem is Analyzer analyzer))
                {
                    MessageBox.Show("Chọn máy đọc QC trước khi lưu.");
                    return;
                }

                string directory = AnalyzerDirectoryTextBox.Text.Trim();
                if (directory.Length == 0)
                {
                    MessageBox.Show("Nhập thư mục log của máy đã chọn.");
                    return;
                }

                var config = (_config ?? new AppConfig()).WithAnalyzerSettings(
                    analyzer, Path.GetFullPath(directory), txtIpAddress.Text.Trim(), port);

                string json = JsonConvert.SerializeObject(
                    config,
                    Newtonsoft.Json.Formatting.Indented);

                File.WriteAllText(ConfigFilePath, json);
                _config = config;

                MessageBox.Show($"Đã lưu cấu hình {analyzer}. Mở lại Client Auto để áp dụng cấu hình đọc QC.");
            }
            catch (Exception ex)
            {
                MessageBox.Show(
                    $"Lỗi lưu file cấu hình:\n{ex.Message}",
                    "Error",
                    MessageBoxButton.OK,
                    MessageBoxImage.Error);
            }
        }

        private void BtnSaveData_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(txtData.Text))
                {
                    MessageBox.Show("Data cannot be empty.");
                    return;
                }

                // Append data to the file with a new line
                File.AppendAllText(DataFilePath, txtData.Text + Environment.NewLine);

                // Verify if the file was created successfully
                if (File.Exists(DataFilePath))
                {
                    string savedData = File.ReadAllText(DataFilePath);
                    if (savedData.Contains(txtData.Text))
                    {
                        MessageBox.Show("Data saved successfully.");
                    }
                    else
                    {
                        MessageBox.Show("Data was not saved correctly.");
                    }
                }
                else
                {
                    MessageBox.Show("Failed to create data file.");
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Error saving data: {ex.Message}");
            }
        }

        private void btnReadQC_Click(object sender, RoutedEventArgs e)
        {
            //ReadExistingXmlFiles();
        }

        private void StartCobasWatcher(string directory)
        {
            try
            {
                // DirectoryPath là thư mục root, ví dụ: D:\PureCobas
                // Accept either the Cobas root directory or Logs itself.
                string configuredPath = directory
                    .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

                _cobasLogDirectoryPath = string.Equals(
                    Path.GetFileName(configuredPath), "Logs",
                    StringComparison.OrdinalIgnoreCase)
                    ? configuredPath
                    : Path.Combine(directory, "Logs");

                if (!Directory.Exists(_cobasLogDirectoryPath))
                {
                    LogActivity(
                        $"Chưa có thư mục Logs của Cobas: {_cobasLogDirectoryPath}");

                    StartCobasLogDirectoryWatcher();

                    return;
                }

                StartCobasTodayFileWatcher();
            }
            catch (Exception ex)
            {
                LogActivity(
                    $"Lỗi khởi động theo dõi file Cobas: {ex.Message}");
            }
        }

        private void OnCobasFileChanged(
            object sender,
            FileSystemEventArgs e)
        {
            if (!string.Equals(
                    e.FullPath,
                    _cobasLogFilePath,
                    StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            Task.Run(() => ReadCobasFile(e.FullPath));
        }

        private void ReadCobasFile(string filePath)
        {
            lock (_cobasReadLock)
            {
                const int maxAttempts = 10;

                for (int attempt = 0; attempt < maxAttempts; attempt++)
                {
                    try
                    {
                        if (!File.Exists(filePath))
                        {
                            return;
                        }

                        using (var fileStream = new FileStream(
                            filePath,
                            FileMode.Open,
                            FileAccess.Read,
                            FileShare.ReadWrite))
                        {
                            if (fileStream.Length < _cobasReadPosition)
                            {
                                // File bị truncate hoặc tạo lại.
                                _cobasReadPosition = 0;
                                _cobasPendingContent = string.Empty;
                            }

                            fileStream.Seek(
                                _cobasReadPosition,
                                SeekOrigin.Begin);

                            using (var reader = new StreamReader(
                                fileStream,
                                Encoding.UTF8,
                                true))
                            {
                                string newContent = reader.ReadToEnd();

                                _cobasReadPosition = fileStream.Position;

                                if (!string.IsNullOrEmpty(newContent))
                                {
                                    _cobasPendingContent += newContent;
                                    ProcessCobasMessages();
                                }
                            }
                        }

                        return;
                    }
                    catch (IOException)
                    {
                        Task.Delay(300).Wait();
                    }
                    catch (Exception ex)
                    {
                        LogActivity(
                            $"Lỗi đọc file Cobas '{filePath}': {ex.Message}");

                        return;
                    }
                }

                LogActivity(
                    $"Không thể đọc file Cobas sau {maxAttempts} lần: {filePath}");
            }
        }

        private void ProcessCobasMessages()
        {
            while (TryReadCobasLogMessage(out string message))
            {
                List<string> modules = GetCobasQcModules(message);
                if (modules.Count == 0)
                    continue;

                string source = string.Join(" + ", modules);
                LogCobasQc($"Phát hiện QC {source}. Đang gửi server...");
                SendCobasData(message, source);
            }
        }

        private bool TryReadCobasLogMessage(out string message)
        {
            message = string.Empty;
            while (true)
            {
                Match start = Regex.Match(_cobasPendingContent, @"<VT>|\x0B");
                if (!start.Success)
                {
                    // Preserve a partial textual <VT> at the end of the read.
                    if (_cobasPendingContent.Length > 3)
                        _cobasPendingContent = _cobasPendingContent.Substring(_cobasPendingContent.Length - 3);
                    return false;
                }

                if (start.Index > 0)
                    _cobasPendingContent = _cobasPendingContent.Substring(start.Index);

                bool textual = start.Value == "<VT>";
                string endMarker = textual ? "<FS><CR>" : "\u001C\r";
                int end = _cobasPendingContent.IndexOf(endMarker, start.Length, StringComparison.Ordinal);
                Match next = Regex.Match(_cobasPendingContent.Substring(start.Length), @"<VT>|\x0B");
                if (next.Success && (end < 0 || start.Length + next.Index < end))
                {
                    LogActivity("Bỏ qua bản tin Cobas bị thiếu phần cuối.");
                    _cobasPendingContent = _cobasPendingContent.Substring(start.Length + next.Index);
                    continue;
                }

                if (end < 0)
                    return false;

                int length = end + endMarker.Length;
                message = _cobasPendingContent.Substring(0, length);
                _cobasPendingContent = _cobasPendingContent.Substring(length);
                if (textual)
                {
                    message = message.Replace("\r", "").Replace("\n", "")
                        .Replace("<VT>", "\u000B").Replace("<FS>", "\u001C").Replace("<CR>", "\r");
                }
                return true;
            }
        }

        private static List<string> GetCobasQcModules(string message)
        {
            var modules = new List<string>();
            bool isResultMessage = false;
            bool isQcSample = false;
            string order = string.Empty;

            foreach (string segment in message.Split(
                new[] { '\u000B', '\u001C', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
            {
                string[] fields = segment.Split('|');
                switch (fields[0])
                {
                    case "MSH":
                        isResultMessage = fields.Length > 8 &&
                            fields[8].StartsWith("OUL^R22^", StringComparison.OrdinalIgnoreCase);
                        break;
                    case "SPM":
                        isQcSample = fields.Length > 11 &&
                            string.Equals(fields[11].Split('^')[0], "Q", StringComparison.OrdinalIgnoreCase);
                        order = string.Empty;
                        break;
                    case "OBR":
                        order = fields.Length > 4 ? fields[4].Split('^')[0].Trim() : string.Empty;
                        break;
                    case "OBX":
                        if (isResultMessage && isQcSample && order.Length > 0 && fields.Length > 5 &&
                            string.Equals(order, fields[3].Split('^')[0].Trim(), StringComparison.OrdinalIgnoreCase) &&
                            double.TryParse(fields[5], NumberStyles.Float, CultureInfo.InvariantCulture, out double value) &&
                            !double.IsNaN(value) && !double.IsInfinity(value))
                        {
                            string module = fields.Length > 18
                                ? fields[18].Split('~')[0].Split('^')[0].Trim().Replace(" ", "")
                                : string.Empty;

                            string name;
                            switch (module.ToLowerInvariant())
                            {
                                case "c303":
                                    name = "Cobas c303";
                                    break;
                                case "ise":
                                    name = "ISE";
                                    break;
                                case "e402":
                                    name = "Cobas e402";
                                    break;
                                default:
                                    name = "Cobas (chưa xác định module)";
                                    break;
                            }

                            if (!modules.Contains(name))
                                modules.Add(name);

                            order = string.Empty;
                        }
                        break;
                }
            }

            return modules;
        }

        private void LogCobasQc(string message)
        {
            LogActivity(message);
            try
            {
                DateTime now = DateTime.Now;
                Directory.CreateDirectory(CobasQcLogDirectory);
                string fileName = "cobas-qc-" + now.ToString("yyyyMMdd", CultureInfo.InvariantCulture) + ".log";
                string timestamp = now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
                File.AppendAllText(Path.Combine(CobasQcLogDirectory, fileName),
                    $"[{timestamp}] {message}{Environment.NewLine}", Encoding.UTF8);
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                LogActivity($"Không ghi được file log QC Cobas: {ex.Message}");
            }
        }

        private void SendCobasData(string data, string source)
        {
            try
            {
                string serverIp = _activeMonitorConfig.ServerIP;
                int port = _activeMonitorConfig.Port;

                using (var client = new TcpClient())
                {
                    client.Connect(serverIp, port);

                    using (NetworkStream stream = client.GetStream())
                    {
                        byte[] bytes = Encoding.UTF8.GetBytes(data);
                        stream.Write(bytes, 0, bytes.Length);
                    }
                }

                LogCobasQc($"Đã gửi QC {source} qua TCP.");
            }
            catch (Exception ex)
            {
                LogCobasQc($"Lỗi gửi QC {source} đến server: {ex.Message}");
            }
        }

        private void StartCobasLogDirectoryWatcher()
        {
            _cobasWatcher?.Dispose();

            DirectoryTextBox.Text = _cobasLogDirectoryPath;
            StatusTextBlock.Text = $"Đang chờ thư mục Logs của Cobas: {_cobasLogDirectoryPath}";
            _cobasWatcher = new FileSystemWatcher
            {
                Path = Path.GetDirectoryName(_cobasLogDirectoryPath),
                Filter = "Logs",
                NotifyFilter = NotifyFilters.DirectoryName,
                IncludeSubdirectories = false
            };

            _cobasWatcher.Created += (sender, e) =>
            {
                if (!Directory.Exists(e.FullPath))
                {
                    return;
                }

                Dispatcher.BeginInvoke(new Action(() =>
                {
                    LogActivity(
                        $"Đã phát hiện thư mục Cobas Logs: {e.FullPath}");

                    StartCobasTodayFileWatcher();
                }));
            };

            _cobasWatcher.EnableRaisingEvents = true;

            LogActivity(
                $"Đang chờ thư mục Cobas Logs: {_cobasLogDirectoryPath}");
        }

        private void StartCobasTodayFileWatcher()
        {
            try
            {
                if (!Directory.Exists(_cobasLogDirectoryPath))
                {
                    StartCobasLogDirectoryWatcher();

                    return;
                }

                string todayFileName =
                    $"cobas-pure-{DateTime.Now:yyyyMMdd}.log";

                string todayFilePath =
                    Path.Combine(
                        _cobasLogDirectoryPath,
                        todayFileName);

                _cobasLogFilePath = todayFilePath;
                DirectoryTextBox.Text = _cobasLogDirectoryPath;
                FilterTextBox.Text = todayFileName;
                StatusTextBlock.Text = "Đang theo dõi dữ liệu QC Cobas: " + todayFileName;

                _cobasWatcher?.Dispose();

                _cobasWatcher = new FileSystemWatcher
                {
                    Path = _cobasLogDirectoryPath,
                    Filter = todayFileName,
                    NotifyFilter =
                        NotifyFilters.FileName |
                        NotifyFilters.Size |
                        NotifyFilters.LastWrite,
                    IncludeSubdirectories = false
                };

                _cobasWatcher.Created += OnCobasFileChanged;
                _cobasWatcher.Changed += OnCobasFileChanged;

                _cobasWatcher.EnableRaisingEvents = true;

                if (File.Exists(todayFilePath))
                {
                    // Chỉ đọc dữ liệu mới phát sinh sau khi chương trình chạy.
                    _cobasReadPosition =
                        GetFileEndPosition(todayFilePath);

                    LogActivity(
                        $"Đã tìm thấy file Cobas hôm nay: {todayFilePath}");
                }
                else
                {
                    _cobasReadPosition = 0;

                    LogActivity(
                        $"Chưa có file Cobas hôm nay, đang chờ: {todayFilePath}");
                }
            }
            catch (Exception ex)
            {
                LogActivity(
                    $"Lỗi theo dõi file Cobas hôm nay: {ex.Message}");
            }
        }

        private void StartAlinityQcWatcher(string directory)
        {
            try
            {
                // Theo dõi trực tiếp thư mục Root
                _alinityLogDirectoryPath = directory;

                StartAlinityTodayFileWatcher();
            }
            catch (Exception ex)
            {
                LogActivity(
                    $"Lỗi khởi động theo dõi Alinity: {ex.Message}");
            }
        }
        private void OnAlinityQcFileChanged(
            object sender,
            FileSystemEventArgs e)
        {
            if (!string.Equals(
                    e.FullPath,
                    _alinityQcFilePath,
                    StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            Task.Run(() => ReadAlinityQcFile(e.FullPath));
        }

        private void ReadAlinityQcFile(string filePath)
        {
            lock (_alinityReadLock)
            {
                const int maxAttempts = 10;

                for (int attempt = 0; attempt < maxAttempts; attempt++)
                {
                    try
                    {
                        if (!File.Exists(filePath))
                        {
                            return;
                        }

                        string newContent;

                        using (var fileStream = new FileStream(
                            filePath,
                            FileMode.Open,
                            FileAccess.Read,
                            FileShare.ReadWrite))
                        {
                            if (fileStream.Length < _alinityReadPosition)
                            {
                                // File bị tạo lại hoặc bị truncate.
                                _alinityReadPosition = 0;
                            }

                            fileStream.Seek(
                                _alinityReadPosition,
                                SeekOrigin.Begin);

                            using (var reader = new StreamReader(
                                fileStream,
                                Encoding.UTF8,
                                true,
                                1024,
                                true))
                            {
                                newContent = reader.ReadToEnd();
                            }

                            _alinityReadPosition = fileStream.Position;

                            if (!string.IsNullOrEmpty(newContent))
                            {
                                ProcessAlinityQcMessage(newContent);
                            }
                        }
                        return;
                    }
                    catch (IOException)
                    {
                        Task.Delay(300).Wait();
                    }
                    catch (Exception ex)
                    {
                        LogActivity(
                            $"Lỗi đọc file QC Alinity '{filePath}': " +
                            $"{ex.Message}");

                        return;
                    }
                }

                LogActivity(
                    $"Không thể đọc file QC Alinity sau {maxAttempts} lần.");
            }
        }
        private void ProcessAlinityQcMessage(string newContent)
        {
            if (string.IsNullOrWhiteSpace(newContent))
            {
                return;
            }

            // Chỉ xử lý dữ liệu có chứa LogData
            if (newContent.IndexOf(
                    "LogData",
                    StringComparison.OrdinalIgnoreCase) < 0)
            {
                return;
            }

            // Logdata nhưng không phải dữ liệu QC thì bỏ qua
            if (!ContainsAlinityQcOrder(newContent))
            {
                return;
            }

            LogActivity(
                "Đã nhận diện Logdata QC Alinity. Đang gửi server...");

            SendAlinityQcData(newContent);
        }
        private void ProcessAlinityQcMessages()
        {
            while (true)
            {
                int startIndex = FindAlinityFrameStart(
                    _alinityPendingContent);

                if (startIndex < 0)
                {
                    // Giữ lại STX cuối nếu frame bị chia giữa hai lần đọc.
                    if (_alinityPendingContent.Length > 0)
                    {
                        int lastStx =
                            _alinityPendingContent.LastIndexOf('\u0002');

                        _alinityPendingContent =
                            lastStx >= 0
                                ? _alinityPendingContent.Substring(lastStx)
                                : string.Empty;
                    }

                    return;
                }

                if (startIndex > 0)
                {
                    _alinityPendingContent =
                        _alinityPendingContent.Substring(startIndex);
                }

                int endIndex =
                    _alinityPendingContent.IndexOf('\u0003');

                if (endIndex < 0)
                {
                    // Frame chưa hoàn tất.
                    return;
                }

                string frame =
                    _alinityPendingContent.Substring(
                        0,
                        endIndex + 1);

                _alinityPendingContent =
                    _alinityPendingContent.Substring(endIndex + 1);

                if (!IsAlinityQcFrame(frame))
                {
                    continue;
                }

                ProcessAlinityQcData(frame);
            }
        }

        private static int FindAlinityFrameStart(string content)
        {
            for (int index = 0; index < content.Length - 2; index++)
            {
                if (content[index] != '\u0002')
                {
                    continue;
                }

                char sequenceNumber = content[index + 1];
                char recordType = content[index + 2];

                if (char.IsDigit(sequenceNumber) &&
                    recordType == 'H')
                {
                    return index;
                }
            }

            return -1;
        }

        private static bool IsAlinityQcFrame(string frame)
        {
            string[] records = frame.Split('\u0003');

            foreach (string rawRecord in records)
            {
                int stxIndex = rawRecord.IndexOf('\u0002');

                if (stxIndex < 0)
                {
                    continue;
                }

                string record =
                    rawRecord.Substring(stxIndex + 1)
                        .Trim('\r', '\n');

                int orderIndex = record.IndexOf("O|");

                if (orderIndex <= 0)
                {
                    continue;
                }

                string prefix = record.Substring(0, orderIndex);

                // Prefix phải có dạng: 3O
                if (prefix.Length < 2 ||
                    !char.IsDigit(prefix[0]) ||
                    prefix[prefix.Length - 1] != '3')
                {
                    continue;
                }

                string orderRecord = record.Substring(orderIndex);

                string[] fields = orderRecord.Split('|');

                if (fields.Length == 0)
                {
                    continue;
                }

                string lastField =
                    fields[fields.Length - 1].Trim();

                if (string.Equals(
                        lastField,
                        "Q",
                        StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }

            return false;
        }

        private void ProcessAlinityQcData(string newContent)
        {
            if (!ContainsAlinityQcOrder(newContent))
            {
                return;
            }

            LogActivity(
                "Đã nhận diện dữ liệu QC Alinity. Đang gửi server...");

            SendAlinityQcData(newContent);
        }

        private static bool ContainsAlinityQcOrder(string content)
        {
            if (string.IsNullOrWhiteSpace(content))
            {
                return false;
            }

            string[] records = content.Split(
                new[]
                {
            '\r',
            '\n',
            '\u0003'
                },
                StringSplitOptions.RemoveEmptyEntries);

            foreach (string rawRecord in records)
            {
                int stxIndex = rawRecord.LastIndexOf('\u0002');

                if (stxIndex < 0 ||
                    stxIndex >= rawRecord.Length - 1)
                {
                    continue;
                }

                string record = rawRecord
                    .Substring(stxIndex + 1)
                    .Trim('\r', '\n', ' ');

                // Bản ghi phải bắt đầu bằng dạng 3O|, 4O|...
                if (record.Length < 3 ||
                    !char.IsDigit(record[0]) ||
                    record[1] != 'O' ||
                    record[2] != '|')
                {
                    continue;
                }

                string[] fields = record.Split('|');

                const int actionCodeFieldIndex = 11;

                if (fields.Length <= actionCodeFieldIndex)
                {
                    continue;
                }

                string actionCode =
                    fields[actionCodeFieldIndex].Trim();

                // O-8.4.12 = Q nghĩa là mẫu QC
                if (string.Equals(
                        actionCode,
                        "Q",
                        StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }

            return false;
        }
       

        private void OnAlinityLogDirectoryCreated(
            object sender,
            FileSystemEventArgs e)
        {
            if (!string.Equals(
                    e.FullPath,
                    _alinityLogDirectoryPath,
                    StringComparison.OrdinalIgnoreCase) ||
                !Directory.Exists(e.FullPath))
            {
                return;
            }

            _alinityRootWatcher?.Dispose();

            StartAlinityTodayFileWatcher();
        }

        private void StartAlinityTodayFileWatcher()
        {
            try
            {
                if (!Directory.Exists(_alinityLogDirectoryPath))
                {
                    LogActivity(
                        $"Thư mục Root không tồn tại: {_alinityLogDirectoryPath}");

                    return;
                }

                string todayFileName =
                    $"OrderTestAlinity{DateTime.Now:ddMMyyyy}.log";

                string todayFilePath =
                    Path.Combine(
                        _alinityLogDirectoryPath,
                        todayFileName);

                _alinityQcFilePath = todayFilePath;
                DirectoryTextBox.Text = _alinityLogDirectoryPath;
                FilterTextBox.Text = todayFileName;
                StatusTextBlock.Text = "Đang theo dõi dữ liệu QC Alinity: " + todayFileName;

                _alinityFileWatcher?.Dispose();

                _alinityFileWatcher = new FileSystemWatcher
                {
                    Path = _alinityLogDirectoryPath,
                    Filter = todayFileName,
                    NotifyFilter =
                        NotifyFilters.FileName |
                        NotifyFilters.Size |
                        NotifyFilters.LastWrite,
                    IncludeSubdirectories = false
                };

                _alinityFileWatcher.Created +=
                    OnAlinityQcFileChanged;

                _alinityFileWatcher.Changed +=
                    OnAlinityQcFileChanged;

                _alinityFileWatcher.EnableRaisingEvents = true;

                if (File.Exists(todayFilePath))
                {
                    _alinityReadPosition =
                        GetFileEndPosition(todayFilePath);

                    LogActivity(
                        $"Đã tìm thấy file Alinity hôm nay: {todayFilePath}");
                }
                else
                {
                    _alinityReadPosition = 0;

                    LogActivity(
                        $"Đang chờ file Alinity hôm nay: {todayFilePath}");
                }
            }
            catch (Exception ex)
            {
                LogActivity(
                    $"Lỗi theo dõi file Alinity: {ex.Message}");
            }
        }

        private void SendAlinityQcData(string qcFrame)
        {
            try
            {
                AppConfig config = _activeMonitorConfig;
                if (config == null ||
                    string.IsNullOrWhiteSpace(config.ServerIP) ||
                    config.Port <= 0 ||
                    config.Port > 65535)
                {
                    LogActivity(
                        "Cấu hình server không hợp lệ.");

                    return;
                }

                string serverIp = config.ServerIP;
                int serverPort = config.Port;

                byte[] bytes =
                    Encoding.UTF8.GetBytes(qcFrame);

                using (var client = new TcpClient())
                {
                    client.Connect(serverIp, serverPort);

                    using (NetworkStream stream = client.GetStream())
                    {
                        stream.Write(
                            bytes,
                            0,
                            bytes.Length);

                        stream.Flush();
                    }
                }

                LogActivity(
                    $"Gửi dữ liệu QC Alinity thành công đến " +
                    $"{serverIp}:{serverPort}.");
            }
            catch (Exception ex)
            {
                LogActivity(
                    $"Lỗi gửi dữ liệu QC Alinity đến server: {ex.Message}");
            }
        }
    }
}
