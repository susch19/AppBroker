using Newtonsoft.Json;
using Newtonsoft.Json.Converters;

namespace AppBroker.Core.DynamicUI;

[JsonConverter(typeof(StringEnumConverter))]
public enum EditType { Button, RaisedButton, FloatingActionButton, IconButton, Toggle, Dropdown, Slider, Input, Icon, Radial }
