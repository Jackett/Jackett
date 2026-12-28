using System;
using System.Collections.Generic;
using Newtonsoft.Json;
using Newtonsoft.Json.Converters;

namespace Jackett.Common.Models.DTO
{
    [JsonConverter(typeof(StringEnumConverter))]
    public enum AppSyncActionType
    {
        Create,
        Update,
        Delete,

        // Created by the user. Only reported, never changed
        AlreadyExists,

        // Configured in Jackett, but excluded from the app by the user. Only reported
        Excluded
    }

    public class AppSyncIndexerResult
    {
        public string IndexerId { get; set; }
        public string Name { get; set; }
        public AppSyncActionType Action { get; set; }

        // Null if the action was successful
        public string Error { get; set; }
    }

    public class AppSyncRunResult
    {
        public DateTime Date { get; set; }

        // Problem that affects the whole app, for example that it is unreachable. Null if there is none
        public string Error { get; set; }

        public List<AppSyncIndexerResult> Indexers { get; set; } = new List<AppSyncIndexerResult>();
    }
}
