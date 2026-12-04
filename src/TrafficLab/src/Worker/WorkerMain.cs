using System;
using System.IO;

namespace TrafficLab;

internal static class WorkerMain
{
    public static int Main(string[] args)
    {
        Console.OutputEncoding = Format.Utf8;
        if (args.Length == 1 && args[0] is "--help" or "-h")
        {
            Console.WriteLine("TrafficNode.exe [--config <node.json>] [--control-stdin]");
            return 0;
        }
        // ランチャー管理下では従来どおり起動後にポートを確定させる。
        if (args.Length == 3 && int.TryParse(args[0], out var port) &&
            (args[1] == "Traffic" || Format.Service(args[1]) || Format.Scripted(args[1])) && args[2] is "raw" or "framed")
            return Worker.Run(port, args[1], args[2] == "raw");

        bool preparing = args is ["--config-dir", _, "--control-stdin", "--prepare"];
        bool controlled = preparing || (args.Length == 3 && args[2] == "--control-stdin");
        if (args.Length != 0 && !preparing && ((args.Length != 2 && !controlled) || args[0] is not ("--config" or "--config-dir")))
        {
            Console.Error.WriteLine("使い方: TrafficNode.exe [--config <node.json>] [--control-stdin]");
            return 2;
        }
        try
        {
            var path = args.Length == 0 ? NodeConfiguration.InDirectory(AppContext.BaseDirectory)
                : args[0] == "--config-dir" ? NodeConfiguration.InDirectory(args[1]) : Path.GetFullPath(args[1]);
            var config = NodeConfiguration.Load(path, preparing);
            return Worker.Run(config.ListenPort, config.Kind, config.RawTcp, config, controlled, path, preparing);
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex.Message);
            return 1;
        }
    }
}
