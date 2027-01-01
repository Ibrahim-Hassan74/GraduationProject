namespace SmartMicrobus.Core.Domain.Entities
{
    public class Queue : BaseEntity<Guid>
    {
        public Guid StationId { get; set; }
        public Station Station { get; set; } = null!;

        public Guid RouteId { get; set; }
        public Route Route { get; set; } = null!;

        public long NextSequence { get; set; } = 1;

        public ICollection<QueueItem> Items { get; set; } = new List<QueueItem>();
    }
}
