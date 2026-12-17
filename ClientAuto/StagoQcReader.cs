using System;
using System.Collections.Generic;
using System.Text;
using System.Text.RegularExpressions;

namespace ClientAuto
{
    internal sealed class StagoQcReader
    {
        private static readonly HashSet<string> QcOrderCodes = new HashSet<string>
        {
            "11326", "11377", "12046", "12047"
        };

        private static readonly Regex RecordPattern = new Regex(
            @"^\d+([A-Z])\|", RegexOptions.CultureInvariant);

        private readonly StringBuilder _message = new StringBuilder();
        private string _pending = string.Empty;
        private bool _isQc;
        private bool _hasOrder;
        private bool _hasResult;

        public void Reset()
        {
            _pending = string.Empty;
            _message.Clear();
            _isQc = false;
            _hasOrder = false;
            _hasResult = false;
        }

        public void Read(string content, Queue<string> messages)
        {
            string data = _pending + content;
            _pending = string.Empty;
            int start = data.IndexOf('\u0002');

            while (start >= 0)
            {
                int end = data.IndexOf('\u0003', start + 1);
                int next = data.IndexOf('\u0002', start + 1);
                if (next >= 0 && (end < 0 || next <= end + 2))
                {
                    // The next record arrived before this record's checksum.
                    _message.Clear();
                    start = next;
                    continue;
                }

                if (end < 0 || data.Length - end < 3)
                {
                    _pending = data.Substring(start);
                    return;
                }

                if (Uri.IsHexDigit(data[end + 1]) && Uri.IsHexDigit(data[end + 2]))
                {
                    string record = data.Substring(start + 1, end - start - 1)
                        .TrimEnd('\r', '\n');
                    string frame = data.Substring(start, end + 3 - start);
                    ReadRecord(record, frame, messages);
                }
                else
                {
                    _message.Clear();
                }

                start = next;
            }
        }

        private void ReadRecord(string record, string frame, Queue<string> messages)
        {
            Match match = RecordPattern.Match(record);
            if (!match.Success)
            {
                return;
            }

            string[] fields = record.Split('|');
            switch (match.Groups[1].Value)
            {
                case "H":
                    _message.Clear();
                    _isQc = fields.Length > 11 && fields[11] == "Q";
                    _hasOrder = false;
                    _hasResult = false;
                    if (_isQc)
                    {
                        // The server's existing Stago handler expects the payload to start at 1H|.
                        _message.Append(frame, 1, frame.Length - 1);
                    }
                    return;
                case "O":
                    _hasOrder = fields.Length > 2 && QcOrderCodes.Contains(fields[2]);
                    _isQc &= _hasOrder;
                    break;
                case "R":
                    _hasResult |= _hasOrder && fields.Length > 3 && fields[3].Length > 0;
                    break;
            }

            if (!_isQc || _message.Length == 0)
            {
                return;
            }

            _message.Append("\r\n").Append(frame);
            if (match.Groups[1].Value == "L")
            {
                if (_hasResult)
                {
                    messages.Enqueue(_message.ToString());
                }

                _message.Clear();
            }
        }
    }
}
