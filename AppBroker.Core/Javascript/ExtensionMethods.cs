using NiL.JS.Core;

namespace AppBroker.Core.Javascript;

public static class ExtensionMethods
{
    public static Context DefineFunction(this Context context, string name, Delegate @delegate)
    {
        context.DefineVariable(name).Assign(JSValue.Marshal(@delegate));
        return context;
    }
}
