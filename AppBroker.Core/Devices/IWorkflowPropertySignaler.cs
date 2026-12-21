using System.Runtime.CompilerServices;
using System.Runtime.Versioning;

namespace AppBroker.Core.Devices;

[RequiresPreviewFeatures]
public interface IWorkflowPropertySignaler
{
    public static abstract void PropertyChanged<T>(T newValue, T oldValue, string friendlyName, long id, string typeName, [CallerMemberName] string propertyName = "");
}
