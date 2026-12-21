using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace AppBroker.Core.Database.Model;

[Table("Apps")]
public class AppModel
{
    [Key]
    public Guid Id { get; set; }
    public string Name { get; set; }

    [InverseProperty(nameof(AppConfigModel.App))]
    public virtual ICollection<AppConfigModel> Configs { get; set; }
}
