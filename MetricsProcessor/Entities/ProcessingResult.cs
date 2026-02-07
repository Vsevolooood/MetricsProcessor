namespace MetricsProcessor.Entities
{
    public class ProcessingResult
    {
        public int Id { get; set; }
        public string FileName { get; set; } = string.Empty;

        // Интегральные результаты
        public double TimeDeltaSeconds { get; set; }  // дельта времени
        public DateTime MinDate { get; set; }         // минимальная дата
        public double AvgExecutionTime { get; set; }  // среднее время выполнения
        public double AvgValue { get; set; }          // среднее значение
        public double MedianValue { get; set; }       // медиана
        public double MaxValue { get; set; }          // максимальное значение
        public double MinValue { get; set; }          // минимальное значение

        public DateTime ProcessedAt { get; set; } = DateTime.UtcNow;
    }
}