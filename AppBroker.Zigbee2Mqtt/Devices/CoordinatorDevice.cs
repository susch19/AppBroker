using AppBroker.Core;

using MQTTnet;

using Newtonsoft.Json.Linq;

namespace AppBroker.Zigbee2Mqtt.Devices;

public class CoordinatorDevice : Zigbee2MqttDevice
{
    public CoordinatorDevice(Zigbee2MqttDeviceJson device, long id) : base(device, id)
    {
    }

    public override async Task UpdateFromApp(Command command, List<JToken> parameters)
    {
        var cmd = (int)command;


        switch (cmd)
        {
            case 170:
                if (parameters.Count < 1)
                    break;
                var enable = parameters[0].ToObject<bool>();
                int time = 300; //default to 5 mins
                if (parameters.Count > 1)
                    time = parameters[1].ToObject<int>();
                await client.PublishStringAsync("zigbee2mqtt/bridge/request/permit_join", $$"""{"value": {{enable}}, "time": {{time}}}""");

                break;
            case 171:
                if (parameters.Count < 1)
                    break;
                //https://www.zigbee2mqtt.io/guide/usage/mqtt_topics_and_messages.html#zigbee2mqtt-bridge-request
                // implement remove, remove force and remove block variants
                await client.PublishStringAsync("zigbee2mqtt/bridge/request/device/remove", $$"""{}""");
                break;
            case 173:
                await client.PublishStringAsync("zigbee2mqtt/bridge/request/restart");
                break;
            case 174:
                await client.PublishStringAsync("zigbee2mqtt/bridge/request/backup");
                break;

            default:
                break;
        }

        await base.UpdateFromApp(command, parameters);
    }
}
