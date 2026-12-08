using System;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;
using System.Web.Script.Serialization;

internal static class Program
{
    private static readonly JavaScriptSerializer Json = new JavaScriptSerializer();

    [STAThread]
    private static int Main()
    {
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
    public string name { get; set; }
    public string source { get; set; }
    public string[] folders { get; set; }
}
