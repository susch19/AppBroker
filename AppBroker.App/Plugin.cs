
using AppBroker.App.Hubs;

using AppBroker.Plugins.Extension;

using AppBrokerASP.Extension;

using NLog;

namespace AppBroker.App;

internal class Plugin : IPlugin
{
    public string Name => "App";

    public int LoadOrder => 0;

    public bool Initialize(LogFactory logFactory)
    {
        return true;
    }
}

internal class ServiceExtender : IServiceExtender
{

    public IEnumerable<Type> GetHubTypes()
    {
        yield return typeof(SmartHome);
        yield return typeof(HistoryHub);
        yield return typeof(DeviceHub);
        yield return typeof(LayoutHub);
    }
}
