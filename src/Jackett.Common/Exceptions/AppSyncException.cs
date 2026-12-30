using System;

namespace Jackett.Common.Exceptions
{
    // The message may contain API keys sent by the app, so it has to be cleansed before it is logged or shown
    public class AppSyncException : Exception
    {
        public bool IsNotFound { get; set; }

        // The app did not answer, but it may have received the request and finish it later
        public bool MayHaveSucceeded { get; set; }

        public AppSyncException(string message, Exception innerException = null)
            : base(message, innerException)
        {
        }
    }
}
