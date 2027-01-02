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
        UpToDate,
        AlreadyExists,
        NoMatchingCategories,
        Excluded
    }

    public class AppSyncIndexerResult
    {
        public string IndexerId { get; set; }
        public string Name { get; set; }
        public AppSyncActionType Action { get; set; }
        public string Error { get; set; }
    }

    public class AppSyncRunResult
    {
        public DateTime Date { get; set; }
        public string Error { get; set; }
        public List<AppSyncIndexerResult> Indexers { get; set; } = new List<AppSyncIndexerResult>();
    }
}
