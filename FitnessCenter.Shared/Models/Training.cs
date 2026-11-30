namespace FitnessCenter.Shared.Models
{
    public class Training
    {
        public int Id { get; set; }
        public int ClientId { get; set; }
        public int TrainerId { get; set; }
        public DateTime DateTime { get; set; }
        public int DurationMinutes { get; set; }
        public int AvailablePlaces { get; set; }
        public string Status { get; set; } = "Scheduled"; // Scheduled, Completed, Cancelled
        
    }
}
