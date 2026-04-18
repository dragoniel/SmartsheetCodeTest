namespace CodeTest.Models
{
    internal class AppSettings
    {
        public string CsvFilePath { get; set; }
        public FileColumns ColumsIndex { get; set; }
        public string WorkspaceName { get; set; }
        public string SheetName { get; set; }
        public string SmartsheetToken { get; set; }
    }
}
