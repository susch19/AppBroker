using System.Runtime.CompilerServices;
using System.Runtime.Versioning;

namespace AppBroker.Core.Devices;

[RequiresPreviewFeatures]
public interface IWorkflowDeviceSignaler
{
    public abstract static void DeviceChanged<TDevice, TValue>(TValue newValue, TValue oldValue, TDevice device, string deviceName, long deviceId, string typeName, [CallerMemberName] string propertyName = "");
}
