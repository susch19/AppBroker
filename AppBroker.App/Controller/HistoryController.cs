using AppBroker.Core;
using AppBroker.Core.Managers;
using AppBroker.History;

using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;

using HistoryModel = AppBroker.History.Models.History;

namespace AppBroker.App.Controller;

public record struct SetHistoryRequest(bool Enable, List<long> Ids, string Name);

public record DeleteHistoryRequest(
    List<long>? Ids = null,
    long? DeviceId = null,
    string? PropertyName = null,
    DateTime? From = null,
    DateTime? To = null
);

[Route("app/history")]
public class HistoryController : ControllerBase
{
    private readonly HistoryManager historyManager;
    private readonly IDeviceManager deviceManager;

    public HistoryController(HistoryManager historyManager, IDeviceManager deviceManager)
    {
        this.historyManager = historyManager;
        this.deviceManager = deviceManager;
    }

    [HttpGet("settings")]
    public List<HistoryPropertyState> GetHistoryPropertySettings()
    {
        var existingProperties = historyManager
            .GetHistoryProperties()
            .GroupBy(x => x.DeviceId)
            .ToDictionary(x => x.Key, x => x.ToArray());
        var allProps = deviceManager
            .Devices
            .Where(x => x.Value.DynamicStateData != null)
            .SelectMany(x => x.Value.DynamicStateData!.Keys.Select(y => new HistoryPropertyState(x.Key, y, false)))
            .GroupBy(x => x.DeviceId)
            .ToDictionary((x) => x.Key, x => x.ToArray());

        List<HistoryPropertyState> ret = new(allProps.Values.Count);

        foreach (var (id, props) in allProps)
        {
            if (existingProperties.TryGetValue(id, out var existings))
            {
                foreach (var prop in props)
                {
                    var existing = existings.FirstOrDefault(x => x.PropertyName == prop.PropertyName);
                    ret.Add(existing != default ? existing : prop);
                }
            }
            else
            {
                ret.AddRange(props);
            }
        }

        return ret;

    }


    [HttpPatch]
    public void SetHistories([FromBody] SetHistoryRequest request)
    {
        if (request.Enable)
        {
            foreach (var id in request.Ids)
                historyManager.EnableHistory(id, request.Name);
        }
        else
        {
            foreach (var id in request.Ids)
                historyManager.DisableHistory(id, request.Name);
        }
    }

    [HttpDelete]
    public async Task<Results<Ok<int>, BadRequest<string>>> DeleteHistory([FromBody] DeleteHistoryRequest request)
    {
        if (request is null)
        {
            return TypedResults.BadRequest("Request body cannot be null.");
        }

        var targetIds = request.Ids?.ToList() ?? [];


        int totalDeleted = 0;
        bool processed = false;

        if (targetIds.Count > 0)
        {
            totalDeleted += await historyManager.DeleteHistoryByIds(targetIds);
            processed = true;
        }

        if (!string.IsNullOrWhiteSpace(request.PropertyName) && request.DeviceId.HasValue && (request.From.HasValue || request.To.HasValue))
        {
            totalDeleted += await historyManager.DeleteHistoryByRange(request.PropertyName, request.DeviceId.Value, request.From, request.To);
            processed = true;
        }

        if (processed)
        {
            return TypedResults.Ok(totalDeleted);
        }

        return TypedResults.BadRequest("Please provide either 'Ids' or 'PropertyName' and 'DeviceId' with a date range ('From' / 'To').");
    }

    [HttpDelete("{id:long}")]
    public async Task<Results<Ok<int>, NotFound>> DeleteHistoryById(long id)
    {
        var deleted = await historyManager.DeleteHistoryByIds([id]);
        if (deleted == 0)
        {
            return TypedResults.NotFound();
        }

        return TypedResults.Ok(deleted);
    }

    //Currently not used on the app
    //[HttpGet]
    //public Task<List<HistoryModel>> GetIoBrokerHistories([FromQuery] long id, [FromQuery] DateTime dt)
    //{
    //    if (deviceManager.Devices.TryGetValue(id, out Device? device))
    //    {
    //        return device.GetHistory(dt.Date, dt.Date.AddDays(1).AddSeconds(-1));
    //    }
    //    return Task.FromResult(new List<HistoryModel>());
    //}

    //Currently not used on the app
    //public Task<History> GetIoBrokerHistory(long id, string dt, string propertyName)
    //{
    //    if (deviceManager.Devices.TryGetValue(id, out Device? device))
    //    {
    //        DateTime date = DateTime.Parse(dt).Date;
    //        return device.GetHistory(date, date.AddDays(1).AddSeconds(-1), propertyName);
    //    }
    //    return Task.FromResult(History.Empty);
    //}


    //Currently not used on the app
    //public Task<List<History>> GetIoBrokerHistoriesRange(long id, string dt, string dt2)
    //{
    //    if (deviceManager.Devices.TryGetValue(id, out Device? device))
    //    {
    //        return device.GetHistory(DateTime.Parse(dt), DateTime.Parse(dt2));
    //    }

    //    return Task.FromResult(new List<History>());
    //}

    [HttpGet("range")]
    public async Task<HistoryModel> GetIoBrokerHistoryRange(long id, DateTime from, DateTime to, string propertyName)
    {
        var history = new HistoryModel(propertyName);

        history.HistoryRecords = historyManager.GetHistoryFor(id, propertyName, from, to);

        if (history.HistoryRecords.Count == 1)
        {
            var only = history.HistoryRecords.First();
            history.HistoryRecords.Insert(0, only with { Ts = only.Ts - 100 });
        }

        return history;
    }
}
