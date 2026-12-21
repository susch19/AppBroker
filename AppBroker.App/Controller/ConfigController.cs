using AppBroker.Core.Database;
using AppBroker.Core.Database.Model;

using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;

namespace AppBroker.App.Controller;

[Route("app/config")]
internal class ConfigController : ControllerBase
{
    [HttpGet]
    public ConfigDataModel? GetByKey(string key)
    {
        using var ctx = DbProvider.BrokerDbContext;
        return ctx.ConfigDatas.FirstOrDefault(x => x.Key == key);
    }

    [HttpGet("multi")]
    public List<ConfigDataModel> GetMultipleByKeys([FromQuery] List<string> keys)
    {
        if (keys is null || keys.Count == 0)
        {
            return [];
        }

        using var ctx = DbProvider.BrokerDbContext;
        return ctx.ConfigDatas.Where(x => keys.Contains(x.Key)).ToList();
    }

    [HttpPut]
    public async ValueTask<Results<Ok, Conflict>> Store([FromBody] ConfigDataModel data, [FromQuery] bool allowUpdate = false)
    {
        using var ctx = DbProvider.BrokerDbContext;
        var exists = ctx.ConfigDatas.FirstOrDefault(x => x.Key == data.Key);
        if (exists is not null && allowUpdate)
        {
            exists.Value = data.Value;
        }
        else if (exists is not null && !allowUpdate)
        {
            return TypedResults.Conflict();
        }
        else
        {
            ctx.ConfigDatas.Add(data);
        }

        await ctx.SaveChangesAsync();
        return TypedResults.Ok();
    }
}
