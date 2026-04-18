using CodeTest.Models;
using CodeTest.Services;
using Microsoft.Extensions.Configuration;
using Smartsheet.Api;

namespace CodeTest
{
    internal class Program
    {
        static void Main(string[] args)
        {
            var builder = new ConfigurationBuilder()
                .SetBasePath(Directory.GetCurrentDirectory())
                .AddJsonFile("appsettings.json", optional: false, reloadOnChange: true);
            
            var config = builder.Build();
            var appSettings = config.Get<AppSettings>()
                ?? throw new InvalidOperationException("Failed to bind AppSettings from configuration .");

            try { 

                SmartsheetService svc = new SmartsheetService(appSettings);
                svc.LoadFile();
            
            }
            catch (SmartsheetException ex)
            {
                Console.WriteLine($"Smartsheet API error: {ex.Message}");
            }
            catch (Exception ex)
            {
                Console.WriteLine($"Unexpected error: {ex.Message}");
            }
        }        
    }
}
