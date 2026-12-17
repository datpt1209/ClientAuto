using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace ClientAuto
{
    internal sealed class StagoQcMonitor
    {
        private const string DatePlaceholder = "{date}";
        internal const string DefaultFileNamePattern = "ResultTestStaCompactMax2{date}.log";
        private const int CheckpointSize = 32;

        private readonly string _directory;
        private readonly string _fileNamePattern;
        private readonly Action<string> _status;
        private readonly Action<string> _log;
        private readonly Action<string> _send;
        private readonly StagoQcReader _reader = new StagoQcReader();
        private readonly Queue<string> _messages = new Queue<string>();
        private string _filePath;
        private string _lastStatus;
        private long _position;
        private byte[] _checkpoint = new byte[0];
        private bool _skipExistingAtStartup = true;

        public StagoQcMonitor(string directory, string fileNamePattern, Action<string> status,
            Action<string> log, Action<string> send)
        {
            _directory = Path.GetFullPath(directory);
            _fileNamePattern = string.IsNullOrWhiteSpace(fileNamePattern)
                ? DefaultFileNamePattern
                : fileNamePattern.Trim();
            if (!_fileNamePattern.Contains(DatePlaceholder)
                || _fileNamePattern.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            {
                throw new ArgumentException("StagoFileNamePattern phải là tên file có chứa {date}.");
            }

            _status = status;
            _log = log;
            _send = send;
        }

        public static bool IsLegacyFileName(string fileName)
        {
            return fileName != null && Regex.IsMatch(fileName.Trim(),
                @"^ResultTestStaCompactMax2\d{8}\.log$", RegexOptions.IgnoreCase);
        }

        public async Task RunAsync(CancellationToken token)
        {
            string lastError = null;
            try
            {
                while (!token.IsCancellationRequested)
                {
                    try
                    {
                        Poll(DateTime.Now, token);
                        lastError = null;
                    }
                    catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException
                        || ex is AggregateException || ex is ArgumentException
                        || ex is System.Net.Sockets.SocketException)
                    {
                        string error = ex.GetBaseException().Message;
                        if (error != lastError)
                        {
                            _log("Lỗi xử lý QC StagoCompact, sẽ thử lại: " + error);
                            lastError = error;
                        }
                    }

                    await Task.Delay(1000, token).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
            }
        }

        internal void Poll(DateTime date, CancellationToken token)
        {
            SendPending(token);
            string filePath = Path.Combine(_directory, _fileNamePattern.Replace(
                DatePlaceholder, date.ToString("ddMMyyyy", CultureInfo.InvariantCulture)));
            if (!string.Equals(filePath, _filePath, StringComparison.OrdinalIgnoreCase))
            {
                _filePath = filePath;
                ResetPosition();
            }

            FileStream stream;
            try
            {
                stream = new FileStream(filePath, FileMode.Open, FileAccess.Read,
                    FileShare.ReadWrite | FileShare.Delete);
            }
            catch (FileNotFoundException)
            {
                WaitForFile(filePath);
                return;
            }
            catch (DirectoryNotFoundException)
            {
                WaitForFile(filePath);
                return;
            }

            using (stream)
            using (var bytes = new BinaryReader(stream))
            {
                SetStatus("Đang theo dõi QC StagoCompact: " + filePath);
                long length = stream.Length;
                if (_skipExistingAtStartup)
                {
                    // Match Cobas startup behavior and avoid sending today's entire log again.
                    SavePosition(bytes, length);
                    _skipExistingAtStartup = false;
                    return;
                }

                if (length < _position || !MatchesCheckpoint(bytes))
                {
                    _log("File QC StagoCompact đã được ghi lại. Đọc từ đầu: " + filePath);
                    ResetPosition();
                }

                stream.Position = _position;
                while (stream.Position < length)
                {
                    token.ThrowIfCancellationRequested();
                    byte[] chunk = bytes.ReadBytes((int)Math.Min(16384, length - stream.Position));
                    if (chunk.Length == 0)
                    {
                        break;
                    }

                    long position = stream.Position;
                    _reader.Read(Encoding.ASCII.GetString(chunk), _messages);
                    SavePosition(bytes, position);
                    SendPending(token);
                }
            }
        }

        private void SendPending(CancellationToken token)
        {
            while (_messages.Count > 0)
            {
                token.ThrowIfCancellationRequested();
                _send(_messages.Peek());
                _messages.Dequeue();
                _log("Đã gửi bản tin QC StagoCompact đến server.");
            }
        }

        private bool MatchesCheckpoint(BinaryReader bytes)
        {
            bytes.BaseStream.Position = _position - _checkpoint.Length;
            return bytes.ReadBytes(_checkpoint.Length).SequenceEqual(_checkpoint);
        }

        private void SavePosition(BinaryReader bytes, long position)
        {
            int size = (int)Math.Min(position, CheckpointSize);
            bytes.BaseStream.Position = position - size;
            _checkpoint = bytes.ReadBytes(size);
            _position = position;
        }

        private void ResetPosition()
        {
            _position = 0;
            _checkpoint = new byte[0];
            _reader.Reset();
        }

        private void WaitForFile(string filePath)
        {
            _skipExistingAtStartup = false;
            ResetPosition();
            SetStatus("Đang chờ file QC StagoCompact: " + filePath);
        }

        private void SetStatus(string status)
        {
            if (status != _lastStatus)
            {
                _lastStatus = status;
                _status(status);
                _log(status);
            }
        }
    }
}
