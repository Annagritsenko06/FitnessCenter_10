namespace FitnessCenter.Shared.Models
{
    public class Membership
    {
        public int Id { get; set; }
        public int ClientId { get; set; }
        public string Type { get; set; } = "Monthly"; // Monthly, Yearly
        public DateTime StartDate { get; set; }
        public DateTime EndDate { get; set; }
        public decimal Price { get; set; }
    }
}
