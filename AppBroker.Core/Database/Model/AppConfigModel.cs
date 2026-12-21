using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace AppBroker.Core.Database.Model;

[Table("AppConfigs")]
public class AppConfigModel
{
    [Key, DatabaseGenerated(DatabaseGeneratedOption.None), Column(Order = 0)]
    public string Key { get; set; }

    public string Value { get; set; }

    public Guid AppId { get; set; }

    [Required, ForeignKey("AppId"), Key, Column(Order = 1)]
    public virtual AppModel App { get; set; }
}
