namespace FitnessCenter.Shared.Models
{
    public class Payment
    {
        public int Id { get; set; }
        public int ClientId { get; set; }
        public decimal Amount { get; set; }
        public DateTime Date { get; set; }
        public string Purpose { get; set; } = string.Empty;
    }
}
