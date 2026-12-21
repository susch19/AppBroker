using AppBrokerASP.Plugins;

using NLog;

using System.Text;

namespace AppBrokerASP;

public class Program
{
    public static void Main(string[] args)
    {
        Console.OutputEncoding = Encoding.UTF8;
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

        var pluginLoader = new PluginLoader(LogManager.LogFactory);
        pluginLoader.LoadAssemblies();
        pluginLoader.InitializePlugins(LogManager.LogFactory);
        var runtime = pluginLoader.Plugins.OfType<IRuntimePlugin>().First();
        runtime.InitializeStartup(args);
        runtime.Run();
    }


}
