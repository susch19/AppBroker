using AppBroker.Plugins.Extension;

using AppBrokerASP.Extension;

using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;

using NLog;

namespace AppBroker.CloudConnect;

internal sealed class Plugin : IPlugin
{
    public int LoadOrder => 0;

    public string Name => "CloudConnect";

    public bool Initialize(LogFactory logFactory)
    {
        return true;
    }
}

public sealed class CloudConnectServiceExtender : IServiceExtender
{
    public void ConfigureServices(IServiceCollection serviceCollection)
    {
        serviceCollection.AddSingleton<IStartupFilter, CloudPathBaseStartupFilter>();
        serviceCollection.AddHostedService<CloudConnectorService>();
    }
}
