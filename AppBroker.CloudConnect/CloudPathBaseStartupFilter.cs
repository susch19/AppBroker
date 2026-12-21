using AppBroker.Main.Configuration;

using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;

namespace AppBroker.CloudConnect;

/// <summary>
/// Registers <c>UsePathBase</c> before <c>UseRouting</c> so requests arriving through TcpProxy
/// under <c>/SmartHome/{ConnectionID}/...</c> match local ASP.NET Core and SignalR routes.
/// </summary>
internal sealed class CloudPathBaseStartupFilter(CloudConfig config) : IStartupFilter
{
    public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next)
    {
        return app =>
        {
            if (config.Enabled && !string.IsNullOrWhiteSpace(config.ConnectionID))
            {
                app.UsePathBase($"/SmartHome/{config.ConnectionID.Trim('/')}");
            }

            next(app);
        };
    }
}
