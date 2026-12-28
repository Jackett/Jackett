using System;

namespace Jackett.Common.Exceptions
{
    /// <summary>
    /// Error talking to Sonarr, Radarr or Lidarr. The message is meant to be shown to the user, but it may contain
    /// text sent by the app (for example URLs with API keys), so it has to be cleansed first.
    /// </summary>
    public class ArrException : Exception
    {
        /// <summary>The app, and not something else like a proxy, answered that the resource does not exist</summary>
        public bool IsNotFound { get; set; }

        public ArrException(string message, Exception innerException = null)
            : base(message, innerException)
        {
        }
    }
}
