using System;
using System.Collections.Generic;
using System.Linq;
using Jellyfin.Database.Implementations.Entities;
using Jellyfin.Plugin.RewatchNextUp.Configuration;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Common.Plugins;
using MediaBrowser.Controller;
using MediaBrowser.Controller.Dto;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Plugins;
using MediaBrowser.Model.Dto;
using MediaBrowser.Model.Plugins;
using MediaBrowser.Model.Querying;
using MediaBrowser.Model.Serialization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.RewatchNextUp;

public class Plugin : BasePlugin<RewatchNextUpConfiguration>, IHasWebPages
{
    public Plugin(IApplicationPaths applicationPaths, IXmlSerializer xmlSerializer)
        : base(applicationPaths, xmlSerializer)
    {
        Instance = this;
    }

    public static Plugin? Instance { get; private set; }

    public override string Name => "Rewatch Next Up";

    public override Guid Id => Guid.Parse("a3520f75-7cfe-49e0-9b30-a3c108a5a4ce");

    public override string Description => "Shows the next episode after the latest rewatch position in Next Up.";

    public IEnumerable<PluginPageInfo> GetPages()
        =>
        [
            new PluginPageInfo
            {
                Name = Name,
                EmbeddedResourcePath = $"{GetType().Namespace}.Configuration.configPage.html",
            },
        ];
}

public class ServiceRegistrator : IPluginServiceRegistrator
{
    public void RegisterServices(IServiceCollection serviceCollection, IServerApplicationHost applicationHost)
    {
        serviceCollection.AddScoped<RewatchNextUpFilter>();
        serviceCollection.Configure<MvcOptions>(options => options.Filters.AddService<RewatchNextUpFilter>());
    }
}

public sealed class RewatchNextUpFilter : IActionFilter
{
    private readonly ILibraryManager _libraryManager;
    private readonly IUserManager _userManager;
    private readonly IUserDataManager _userDataManager;
    private readonly IDtoService _dtoService;
    private readonly ILogger<RewatchNextUpFilter> _logger;

    public RewatchNextUpFilter(
        ILibraryManager libraryManager,
        IUserManager userManager,
        IUserDataManager userDataManager,
        IDtoService dtoService,
        ILogger<RewatchNextUpFilter> logger)
    {
        _libraryManager = libraryManager;
        _userManager = userManager;
        _userDataManager = userDataManager;
        _dtoService = dtoService;
        _logger = logger;
    }

    public void OnActionExecuting(ActionExecutingContext context)
    {
        if (!IsNextUp(context.ActionDescriptor)
            || !context.ActionArguments.ContainsKey("enableRewatching"))
        {
            return;
        }

        if (Plugin.Instance?.Configuration.ContinueFromLatestRewatchPosition == true)
        {
            // This setting applies to all clients, including those that explicitly send false.
            context.ActionArguments["enableRewatching"] = true;
        }
        else if (!context.HttpContext.Request.Query.ContainsKey("enableRewatching"))
        {
            // Preserve the existing behavior for clients that do not provide a value.
            context.ActionArguments["enableRewatching"] = true;
        }
    }

    public void OnActionExecuted(ActionExecutedContext context)
    {
        if (!IsNextUp(context.ActionDescriptor)
            || Plugin.Instance?.Configuration.ContinueFromLatestRewatchPosition != true
            || context.Result is not ObjectResult { Value: QueryResult<BaseItemDto> result })
        {
            return;
        }

        var userId = GetGuidArgument(context, "userId");
        var user = userId.HasValue ? _userManager.GetUserById(userId.Value) : null;
        if (user is null)
        {
            return;
        }

        var rewatchCandidates = result.Items?
            .Where(item => item.SeriesId.HasValue)
            .GroupBy(item => item.SeriesId!.Value)
            .Where(group => group.Count() > 1 || group.Any(item => item.UserData?.Played == true))
            .ToArray();
        if (rewatchCandidates is null || rewatchCandidates.Length == 0)
        {
            return;
        }

        var items = result.Items?.ToList() ?? [];
        var changed = false;

        foreach (var candidateGroup in rewatchCandidates)
        {
            var seriesId = candidateGroup.Key;
            try
            {
                var series = _libraryManager.GetItemById<Series>(seriesId);
                if (series is null || !series.IsVisible(user))
                {
                    continue;
                }

                var replacement = FindRewatchNext(series, user);
                if (replacement is null)
                {
                    continue;
                }

                var currentIndices = items
                    .Select((item, index) => (item, index))
                    .Where(pair => pair.item.SeriesId == seriesId)
                    .Select(pair => pair.index)
                    .ToArray();

                // A resumed episode remains the user's immediate playback target.
                if (currentIndices.Any(index => items[index].UserData?.PlaybackPositionTicks > 0))
                {
                    continue;
                }

                if (currentIndices.Length == 0 && result.StartIndex > 0)
                {
                    continue;
                }

                var dto = _dtoService.GetBaseItemDto(replacement, new DtoOptions(), user);
                var previousCount = items.Count;

                if (currentIndices.Length > 0)
                {
                    items[currentIndices[0]] = dto;
                    for (var index = currentIndices.Length - 1; index > 0; index--)
                    {
                        items.RemoveAt(currentIndices[index]);
                    }
                }
                else
                {
                    items.Insert(0, dto);
                }

                changed = true;
                if (items.Count != previousCount)
                {
                    result.TotalRecordCount += items.Count - previousCount;
                }
            }
            catch (Exception exception)
            {
                _logger.LogWarning(exception, "Could not apply the rewatch Next Up selection for series {SeriesId}; preserving the server response.", seriesId);
            }
        }

        if (!changed)
        {
            return;
        }

        context.Result = new ObjectResult(new QueryResult<BaseItemDto>(items.ToArray())
        {
            StartIndex = result.StartIndex,
            TotalRecordCount = Math.Max(result.TotalRecordCount, items.Count),
        })
        {
            StatusCode = context.HttpContext.Response.StatusCode,
        };
    }

    private Episode? FindRewatchNext(Series series, User user)
    {
        var episodes = series.GetEpisodes(user, new DtoOptions(), shouldIncludeMissingEpisodes: false)
            .OfType<Episode>()
            .Where(episode => episode.ParentIndexNumber is > 0 && episode.IndexNumber.HasValue)
            .OrderBy(episode => episode.ParentIndexNumber)
            .ThenBy(episode => episode.IndexNumber)
            .ThenBy(episode => episode.SortName, StringComparer.Ordinal)
            .ToArray();

        if (episodes.Length == 0)
        {
            return null;
        }

        var data = _userDataManager.GetUserDataBatch(episodes, user);
        var lastPlayed = episodes
            .Where(episode => data.TryGetValue(episode.Id, out var userData)
                && userData.Played
                && userData.LastPlayedDate.HasValue)
            .OrderByDescending(episode => data[episode.Id].LastPlayedDate)
            .ThenByDescending(episode => episode.ParentIndexNumber)
            .ThenByDescending(episode => episode.IndexNumber)
            .FirstOrDefault();

        var furthestPlayed = episodes
            .Where(episode => data.TryGetValue(episode.Id, out var userData) && userData.Played)
            .OrderByDescending(episode => episode.ParentIndexNumber)
            .ThenByDescending(episode => episode.IndexNumber)
            .FirstOrDefault();

        if (lastPlayed is null || furthestPlayed is null || ComparePosition(lastPlayed, furthestPlayed) >= 0)
        {
            return null;
        }

        return episodes.FirstOrDefault(episode => ComparePosition(episode, lastPlayed) > 0);
    }

    private static int ComparePosition(Episode left, Episode right)
    {
        var season = Nullable.Compare(left.ParentIndexNumber, right.ParentIndexNumber);
        return season != 0 ? season : Nullable.Compare(left.IndexNumber, right.IndexNumber);
    }

    private static Guid? GetGuidArgument(ActionExecutedContext context, string name)
    {
        if (context.RouteData.Values.TryGetValue(name, out var routeValue)
            && Guid.TryParse(routeValue?.ToString(), out var routeId))
        {
            return routeId;
        }

        if (context.HttpContext.Request.Query.TryGetValue(name, out var queryValue)
            && Guid.TryParse(queryValue.ToString(), out var queryId))
        {
            return queryId;
        }

        return null;
    }

    private static bool IsNextUp(ActionDescriptor descriptor)
        => descriptor is ControllerActionDescriptor
        {
            ControllerName: "TvShows",
            ActionName: "GetNextUp",
        };
}
