using MetricsProcessor.Models;

namespace MetricsProcessor.Services
{
    public interface IFileProcessor
    {
        Task<FileProcessingResult> ProcessFileAsync(IFormFile file, CancellationToken cancellationToken = default);
    }

    public class FileProcessingResult
    {
        public bool Success { get; set; }
        public string? ErrorMessage { get; set; }
        public ProcessingResultDto? Result { get; set; }
    }

    public class UploadResultDto
    {
        public string FileName { get; set; } = string.Empty;
        public double TimeDeltaSeconds { get; set; }
        public DateTime MinDate { get; set; }
        public double AvgExecutionTime { get; set; }
        public double AvgValue { get; set; }
        public double MedianValue { get; set; }
        public double MaxValue { get; set; }
        public double MinValue { get; set; }
    }
}