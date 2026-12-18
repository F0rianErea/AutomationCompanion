using System;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;
using System.Web.Script.Serialization;

internal static class Program
{
    private static readonly JavaScriptSerializer Json = new JavaScriptSerializer();

    internal static bool WriteEnabled { get; private set; }

    [STAThread]
    private static int Main(string[] commandLineArgs)
    {
        WriteEnabled = Array.Exists(commandLineArgs, arg => arg == "--write");
        Console.InputEncoding = new UTF8Encoding(false);
        Console.OutputEncoding = new UTF8Encoding(false);
        string apiDirectory = Environment.GetEnvironmentVariable("TiaApiDir");
        if (string.IsNullOrWhiteSpace(apiDirectory))
        {
            apiDirectory = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                @"Siemens\Automation\Portal V21\PublicAPI\V21\net48");
        }

        AppDomain.CurrentDomain.AssemblyResolve += (_, args) =>
        {
            string name = new AssemblyName(args.Name).Name;
            if (!name.StartsWith("Siemens.Engineering.", StringComparison.Ordinal))
                return null;

            string file = Path.Combine(apiDirectory, name + ".dll");
            return File.Exists(file) ? Assembly.LoadFrom(file) : null;
        };

        return Serve();
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int Serve()
    {
        using (var reader = new TiaReader())
        {
            string line;
            while ((line = Console.ReadLine()) != null)
            {
                object reply;
                try
                {
                    var request = Json.Deserialize<Request>(line);
                    reply = new { ok = true, data = reader.Run(request) };
                }
                catch (Exception error)
                {
                    Console.Error.WriteLine(error);
                    reply = new { ok = false, error = error.GetType().Name + " : " + error.Message };
                }

                Console.WriteLine(Json.Serialize(reply));
                Console.Out.Flush();
            }
        }
        return 0;
    }
}

public sealed class Request
{
    public string operation { get; set; }
    public int pid { get; set; }
    public string project { get; set; }
    public string plc { get; set; }
    public string scope { get; set; }
    public string unit { get; set; }
    public string kind { get; set; }
    public string search { get; set; }
    public string objectId { get; set; }
    public string format { get; set; }
    public int offset { get; set; }
    public int limit { get; set; }
    public int length { get; set; }
    public int matchLimit { get; set; }
    public bool caseSensitive { get; set; }
    public int depth { get; set; }
    public string direction { get; set; }
    public string name { get; set; }
    public string source { get; set; }
    public string expectedSha256 { get; set; }
    public string workspaceName { get; set; }
    public string[] folders { get; set; }
    public string[] attributes { get; set; }
    public string[] memberPaths { get; set; }
    public string address { get; set; }
    public string tableId { get; set; }
    public string commentCulture { get; set; }
    public PlcTagCommentChange[] plcTagComments { get; set; }
    public ExcelPlcTagComment[] excelPlcTagComments { get; set; }
    public bool previewTagComments { get; set; }
    public bool overwriteTagComments { get; set; }
    public string[] objectIds { get; set; }
    public string filePath { get; set; }
    public string outputPath { get; set; }
    public string amlPath { get; set; }
    public string controllerInterface { get; set; }
    public string deviceInterface { get; set; }
    public string ioSystem { get; set; }
    public PlcStationTagTable plcTagTable { get; set; }
    public PlcStationModule[] moduleAddresses { get; set; }
    public PlcStationPlan configuration { get; set; }
    public bool save { get; set; }
    public bool discardChanges { get; set; }
    public string code { get; set; }
    public string planToken { get; set; }
    public string hmi { get; set; }
    public string table { get; set; }
    public bool createTable { get; set; }
    public string connection { get; set; }
    public string mode { get; set; }
    public string dataType { get; set; }
    public string plcTag { get; set; }
    public int? width { get; set; }
    public int? height { get; set; }
    public string itemName { get; set; }
    public string eventName { get; set; }
    public string globalCode { get; set; }
    public bool? asyncScript { get; set; }
    public HmiWidgetChange[] widgets { get; set; }
    public string[] bindingIds { get; set; }
    public AlarmTextChange[] alarmTexts { get; set; }
}

public sealed class HmiWidgetChange
{
    public string name { get; set; }
    public string kind { get; set; }
    public int? left { get; set; }
    public int? top { get; set; }
    public int? width { get; set; }
    public int? height { get; set; }
    public string text { get; set; }
    public string culture { get; set; }
    public string tag { get; set; }
}

public sealed class AlarmTextChange
{
    public string culture { get; set; }
    public string text { get; set; }
}
