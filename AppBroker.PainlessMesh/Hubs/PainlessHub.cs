using AppBroker.Core;

namespace AppBroker.PainlessMesh.Hubs;

public class PainlessHub
{
    public static void UpdateTime()
    {
        IInstanceContainer.Instance.GetDynamic<SmarthomeMeshManager>()?.UpdateTime();
    }
}
