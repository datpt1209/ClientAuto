using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace ClientAuto
{
    public class AppConfig
    {
        public string ServerIP { get; set; }
        public int Port { get; set; }
        public string DirectoryPath { get; set; }
        public string FileName { get; set; }
        public string FileExtension { get; set; }
        public string StagoDirectoryPath { get; set; }
        public string StagoFileNamePattern { get; set; }
    }
}
