using System;
using Newtonsoft.Json;
using Newtonsoft.Json.Converters;

namespace ClientAuto
{
    public enum Analyzer
    {
        Alinity,
        Cobas,
        StagoCompact
    }

    public class AppConfig
    {
        public string ServerIP { get; set; }
        public int Port { get; set; }
        public string DirectoryPath { get; set; }
        public string FileName { get; set; }
        public string FileExtension { get; set; }
        public string StagoDirectoryPath { get; set; }
        public string StagoFileNamePattern { get; set; }
        [JsonConverter(typeof(StringEnumConverter))]
        public Analyzer? SelectedAnalyzer { get; set; }
        public string AlinityDirectoryPath { get; set; }
        public string CobasDirectoryPath { get; set; }

        public Analyzer GetSelectedAnalyzer()
        {
            if (SelectedAnalyzer.HasValue)
            {
                return SelectedAnalyzer.Value;
            }

            // Older installations stored the log folder and sometimes a dated filename.
            if (!string.IsNullOrWhiteSpace(StagoDirectoryPath) ||
                StagoQcMonitor.IsLegacyFileName(FileName))
            {
                return Analyzer.StagoCompact;
            }

            if (!string.IsNullOrWhiteSpace(AlinityDirectoryPath) ||
                (FileName != null && FileName.Trim().StartsWith(
                    "OrderTestAlinity", StringComparison.OrdinalIgnoreCase)))
            {
                return Analyzer.Alinity;
            }

            return Analyzer.Cobas;
        }

        public string GetAnalyzerDirectory(Analyzer analyzer)
        {
            string specificDirectory;
            switch (analyzer)
            {
                case Analyzer.Alinity:
                    specificDirectory = AlinityDirectoryPath;
                    break;
                case Analyzer.Cobas:
                    specificDirectory = CobasDirectoryPath;
                    break;
                case Analyzer.StagoCompact:
                    specificDirectory = StagoDirectoryPath;
                    break;
                default:
                    throw new ArgumentOutOfRangeException(nameof(analyzer));
            }

            return (string.IsNullOrWhiteSpace(specificDirectory) ? DirectoryPath : specificDirectory)?.Trim();
        }

        public AppConfig WithAnalyzerSettings(Analyzer analyzer, string directory, string serverIp, int port)
        {
            var settings = (AppConfig)MemberwiseClone();
            settings.SelectedAnalyzer = analyzer;
            settings.ServerIP = serverIp;
            settings.Port = port;

            switch (analyzer)
            {
                case Analyzer.Alinity:
                    settings.AlinityDirectoryPath = directory;
                    break;
                case Analyzer.Cobas:
                    settings.CobasDirectoryPath = directory;
                    break;
                case Analyzer.StagoCompact:
                    settings.StagoDirectoryPath = directory;
                    break;
                default:
                    throw new ArgumentOutOfRangeException(nameof(analyzer));
            }

            return settings;
        }
    }
}
