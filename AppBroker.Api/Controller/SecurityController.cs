using AppBroker.Main.Configuration;
using AppBroker.Plugins.Configuration;

using Microsoft.AspNetCore.Mvc;

using System.Security.Cryptography;
using System.Text;

namespace AppBroker.Main.Controller;

[Route("security")]
public class SecurityController : ControllerBase
{
    private readonly CloudConfig config;
    private readonly ServerConfig serverConfig;

    public SecurityController(CloudConfig config, ServerConfig serverConfig)
    {
        this.config = config;
        this.serverConfig = serverConfig;
    }

    [HttpGet]
    public AppCloudConfiguration GetSecurityInfo()
    {
        return new AppCloudConfiguration(config.CloudServerHost, config.CloudServerPort,
            SHA256.Create().ComputeHash(Encoding.UTF8.GetBytes(serverConfig.EncryptionPassword)), config.ConnectionID, config.UseSSL);
    }


    public class AppCloudConfiguration
    {
        public string Host { get; set; }
        public ushort Port { get; set; }
        public string Key { get; set; }
        public string Id { get; set; }

        public bool UseSSL { get; set; }
        public AppCloudConfiguration(string host, ushort port, byte[] key, string id, bool useSSL)
        {
            Host = host;
            Port = port;
            Key = Convert.ToBase64String(key);
            Id = id;
            UseSSL = useSSL;
        }
    }

}
