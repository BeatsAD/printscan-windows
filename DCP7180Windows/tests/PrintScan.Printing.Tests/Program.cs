using PrintScan.App;
using PrintScan.Core;

internal static class Program
{
    [STAThread]
    static int Main(string[] args)
    {
        string output = Path.GetFullPath(args[^1]); Directory.CreateDirectory(output);
        try
        {
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.ThrowException);
            Application.SetHighDpiMode(HighDpiMode.PerMonitorV2); Application.EnableVisualStyles(); Application.SetCompatibleTextRenderingDefault(false);
            if (args[0] == "--ui")
            {
                PrintUiRegression.Run(output);
                foreach (int dpi in new[] { 120, 144, 192 }) PrintUiRegression.Run(Path.Combine(output, "dpi" + dpi), dpi, layoutOnly: true);
            }
            else if (args[0] == "--ui-once") PrintUiRegression.Run(output);
            else if (args[0] == "--range-layout") PrintUiRegression.Run(output, int.Parse(args[1]), layoutOnly: true);
            else if (args[0] == "--install") WordSupport.InstallAsync(output, args[1]).GetAwaiter().GetResult();
            else if (args[0] == "--real-board") PrintUiRegression.RealBoard(args[1], args[2], output);
            else throw new ArgumentException("Use --ui/--ui-once <output>, --install <support.zip> <output> or --real-board <installation> <sources> <output>");
            Json.Save(Path.Combine(output, "printing-test-report.json"), new { passed = true, scope = args[0], hardwareOperations = 0 });
            return 0;
        }
        catch (Exception ex) { File.WriteAllText(Path.Combine(output, "printing-test-error.txt"), ex.ToString()); Console.Error.WriteLine(ex); return 1; }
    }
}
