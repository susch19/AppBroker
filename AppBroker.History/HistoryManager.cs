using AppBroker.Core;
using AppBroker.Core.Database;
using AppBroker.Core.Database.History;
using AppBroker.Core.Models;
using AppBroker.History.Models;

using Microsoft.EntityFrameworkCore;

using Newtonsoft.Json.Linq;

using NLog;

namespace AppBroker.History;


public class HistoryManager : IHistoryManager
{
    static HeaterConfig emptyHeaderConfig = new();

    private Logger logger;

    public HistoryManager()
    {
        logger = LogManager.GetLogger(nameof(HistoryManager));
    }

    public void StoreNewState(long id, string name, JToken? oldValue, JToken? newValue)
    {
#if DEBUG
        return;
#endif
        if (newValue is null)
            return;
        using var ctx = DbProvider.HistoryContext;

        var histProp = ctx.Properties
            .FirstOrDefault(x => x.PropertyName == name && x.Enabled == true && x.Device.DeviceId == id);
        if (histProp == default)
            return;

        HistoryValueBase value;
        switch (newValue.Type)
        {
            case JTokenType.Integer:
                value = new HistoryValueLong(newValue.Value<long>());
                break;
            case JTokenType.Float:
                value = new HistoryValueDouble(newValue.Value<double>());
                break;
            case JTokenType.String:
            case JTokenType.Guid:
            case JTokenType.Uri:
                value = new HistoryValueString(newValue.Value<string>());
                break;
            case JTokenType.Boolean:
                value = new HistoryValueBool(newValue.Value<bool>());
                break;
            case JTokenType.Date:
                value = new HistoryValueDateTime(newValue.Value<DateTime>());
                break;
            case JTokenType.TimeSpan:
                value = new HistoryValueTimeSpan(newValue.Value<TimeSpan>());
                break;
            case JTokenType.Object:
                var hc = newValue.ToObject<HeaterConfig>();
                if (hc is not null && hc != emptyHeaderConfig)
                    value = new HistoryValueHeaterConfig(hc);
                else
                {
                    return;
                }
                break;
            default:
                return;
        }
        try
        {

            value.Timestamp = DateTime.UtcNow;
            value.HistoryValue = histProp;
            ctx.Add(value);

            ctx.SaveChanges();
        }
        catch (Exception ex)
        {
            logger.Error($"Error during save of new state. Tried to save {value.GetType().Name} for property {histProp.Id}", ex);
            throw;
        }
    }

    public void EnableHistory(long id, string name)
    {
        using var ctx = DbProvider.HistoryContext;
        var histProp = ctx.Properties
            .FirstOrDefault(x => x.PropertyName == name && x.Device.DeviceId == id);
        if (histProp is null)
        {
            var device = ctx.Devices.FirstOrDefault(x => x.DeviceId == id);
            device ??= ctx.Devices.Add(new HistoryDevice() { DeviceId = id }).Entity;
            histProp = ctx.Properties
                .Add(new HistoryProperty { Enabled = true, PropertyName = name, Device = device })
                .Entity;
        }
        else if (histProp.Enabled)
            return;
        histProp.Enabled = true;
        ctx.SaveChanges();
    }

    public void DisableHistory(long id, string name)
    {
        using var ctx = DbProvider.HistoryContext;
        var histProp = ctx.Properties
            .FirstOrDefault(x => x.PropertyName == name && x.Enabled == true && x.Device.DeviceId == id);
        if (histProp is null || !histProp.Enabled)
            return;
        histProp.Enabled = false;


        ctx.SaveChanges();
    }

    public List<HistoryPropertyState> GetHistoryProperties()
    {
        using var ctx = DbProvider.HistoryContext;
        return ctx.Properties.Include(x => x.Device).Select(x => new HistoryPropertyState(x.Device.DeviceId, x.PropertyName, x.Enabled)).ToList();
    }

    public List<HistoryRecord> GetHistoryFor(long deviceId, string propertyName, DateTime start, DateTime end)
    {
        using var ctx = DbProvider.HistoryContext;

        var histProp = ctx.Properties.FirstOrDefault(x => x.PropertyName == propertyName && x.Device.DeviceId == deviceId);
        if (histProp == default)
            return [];

        var values = ctx.ValueBases
            .Where(x => x.HistoryValueId == histProp.Id
                && x.Timestamp > new DateTime(start.Ticks, DateTimeKind.Utc)
                && x.Timestamp < new DateTime(end.Ticks, DateTimeKind.Utc))
             .ToArray();

        logger.Info($"Loaded {values.Length} values for {propertyName} of device {deviceId} from {start} to {end}");

        return values
            .OfType<HistoryValueDouble>()
            .Select(x => new HistoryRecord(x.Id, x.Value, (long)new TimeSpan(x.Timestamp.Ticks).TotalMilliseconds))
            .Concat(values.OfType<HistoryValueBool>().Select(x => new HistoryRecord(x.Id, x.Value ? 1d : 0d, (long)new TimeSpan(x.Timestamp.Ticks).TotalMilliseconds)))
            .Concat(values.OfType<HistoryValueLong>().Select(x => new HistoryRecord(x.Id, x.Value, (long)new TimeSpan(x.Timestamp.Ticks).TotalMilliseconds)))
            .Concat(values.OfType<HistoryValueString>().Select(x => new HistoryRecord(x.Id, x.Value, (long)new TimeSpan(x.Timestamp.Ticks).TotalMilliseconds)))
            .OrderBy(x => x.Ts)
            .ToList();
    }

    public async Task<int> DeleteHistoryByIds(ICollection<long> ids)
    {
        if (ids is null)
            return 0;

        var idList = ids.Distinct().ToList();
        if (idList.Count == 0)
            return 0;

        using var ctx = DbProvider.HistoryContext;
        int totalDeleted = 0;

        foreach (var chunk in idList.Chunk(1000))
        {
            var toDelete = await ctx.ValueBases.Where(x => chunk.Contains(x.Id)).ToListAsync();
            if (toDelete.Count > 0)
            {
                ctx.ValueBases.RemoveRange(toDelete);
                await ctx.SaveChangesAsync();
                totalDeleted += toDelete.Count;
            }
        }

        logger.Info($"Deleted {totalDeleted} history records for {idList.Count} requested IDs");
        return totalDeleted;
    }

    public async Task<int> DeleteHistoryByRange(string propertyName, long deviceId, DateTime? start, DateTime? end)
    {
        if (string.IsNullOrWhiteSpace(propertyName))
            return 0;

        using var ctx = DbProvider.HistoryContext;

        var propQuery = ctx.Properties.Where(x => x.PropertyName == propertyName && x.DeviceId == deviceId);

        var propIds = await propQuery.Select(x => x.Id).FirstOrDefaultAsync();
        if (propIds == default)
            return 0;

        IQueryable<HistoryValueBase> query = ctx.ValueBases.Where(x => x.HistoryValueId == propIds);

        if (start.HasValue)
        {
            var startUtc = new DateTime(start.Value.Ticks, DateTimeKind.Utc);
            query = query.Where(x => x.Timestamp >= startUtc);
        }

        if (end.HasValue)
        {
            var endUtc = new DateTime(end.Value.Ticks, DateTimeKind.Utc);
            query = query.Where(x => x.Timestamp <= endUtc);
        }

        var toDelete = await query.ToListAsync();
        if (toDelete.Count == 0)
            return 0;

        int totalDeleted = 0;
        foreach (var chunk in toDelete.Chunk(2000))
        {
            ctx.ValueBases.RemoveRange(chunk);
            await ctx.SaveChangesAsync();
            totalDeleted += chunk.Length;
        }

        logger.Info($"Deleted {totalDeleted} history records for property '{propertyName}' (Device: {deviceId}) between {start} and {end}");
        return totalDeleted;
    }
}
