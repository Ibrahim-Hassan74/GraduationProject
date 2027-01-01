namespace SmartMicrobus.Core.Enums
{
    public static class TripCompletionReasons
    {
        public const string Manual = "Manual";
        public const string Arrival = "Arrival";
        public const string Timeout = "Timeout";
        public const string ManagerConfirmed = "ManagerConfirmed";
        public const string ManagerCancelled = "ManagerCancelled";
        public const string ConfirmedAfterTimeout = "ConfirmedAfterTimeout";
        public const string CancelledAfterTimeout = "CancelledAfterTimeout";
    }
}
