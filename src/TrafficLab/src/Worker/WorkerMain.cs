namespace TrafficLab
{
    internal static class WorkerMain
    {
        public static int Main(string[] args)
        {
            int port;
            return args.Length == 3 && int.TryParse(args[0], out port) &&
                (args[1] == "Traffic" || Format.Service(args[1]) || Format.Scripted(args[1])) ? Worker.Run(port, args[1], args[2] == "raw") : 2;
        }
    }
}
