using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace AppBroker.Core.Database.Model;

[Table("ConfigDatas")]
public class ConfigDataModel
{
    [Key, DatabaseGenerated(DatabaseGeneratedOption.None)]
    public string Key { get; set; }

    public string Value { get; set; }
}
