using System;

namespace Jackett.Common.Exceptions
{
    // The message may contain API keys sent by the app, so it has to be cleansed before it is logged or shown
    public class ArrException : Exception
    {
        public bool IsNotFound { get; set; }

        public ArrException(string message, Exception innerException = null)
            : base(message, innerException)
        {
        }
    }
}
