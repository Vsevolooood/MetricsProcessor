namespace MetricsProcessor.Models
{
    public class ResultsFilter
    {
        public string? FileName { get; set; }
        public DateTime? MinDateFrom { get; set; }
        public DateTime? MinDateTo { get; set; }
        public double? AvgValueFrom { get; set; }
        public double? AvgValueTo { get; set; }
        public double? AvgExecutionTimeFrom { get; set; }
        public double? AvgExecutionTimeTo { get; set; }

        public int Page { get; set; } = 1;
        public int PageSize { get; set; } = 20;
    }
}