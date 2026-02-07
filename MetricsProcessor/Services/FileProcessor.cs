using FluentValidation;
using Microsoft.EntityFrameworkCore;
using MetricsProcessor.Data;
using MetricsProcessor.Entities;
using MetricsProcessor.Models;
using System.Globalization;

namespace MetricsProcessor.Services
{
    public class FileProcessor : IFileProcessor
    {
        private readonly AppDbContext _context;
        private readonly IValidator<CsvRecord> _validator;
        private readonly ILogger<FileProcessor> _logger;

        public FileProcessor(AppDbContext context, IValidator<CsvRecord> validator, ILogger<FileProcessor> logger)
        {
            _context = context;
            _validator = validator;
            _logger = logger;
        }

        public async Task<FileProcessingResult> ProcessFileAsync(IFormFile file, CancellationToken cancellationToken = default)
        {
            using var transaction = await _context.Database.BeginTransactionAsync(cancellationToken);

            try
            {
                // 1. Валидация файла
                if (file == null || file.Length == 0)
                    return new FileProcessingResult { Success = false, ErrorMessage = "File is empty" };

                if (!file.FileName.EndsWith(".csv", StringComparison.OrdinalIgnoreCase))
                    return new FileProcessingResult { Success = false, ErrorMessage = "Only CSV files are allowed" };

                // 2. Чтение и парсинг CSV (ручной парсинг)
                List<CsvRecord> records;
                try
                {
                    records = ParseCsvFileManually(file);
                }
                catch (Exception ex)
                {
                    return new FileProcessingResult
                    {
                        Success = false,
                        ErrorMessage = $"CSV parsing error: {ex.Message}"
                    };
                }

                // 3. Валидация количества строк
                if (records.Count < 1 || records.Count > 10000)
                {
                    return new FileProcessingResult
                    {
                        Success = false,
                        ErrorMessage = $"Number of rows must be between 1 and 10000. Got: {records.Count}"
                    };
                }

                // 4. Валидация каждой записи
                foreach (var record in records)
                {
                    var validationResult = await _validator.ValidateAsync(record, cancellationToken);
                    if (!validationResult.IsValid)
                    {
                        return new FileProcessingResult
                        {
                            Success = false,
                            ErrorMessage = $"Validation error at row: {validationResult.Errors.First().ErrorMessage}"
                        };
                    }
                }

                // 5. Удаление существующих данных для этого файла
                var existingValues = await _context.Values
                    .Where(v => v.FileName == file.FileName)
                    .ToListAsync(cancellationToken);

                if (existingValues.Any())
                {
                    _context.Values.RemoveRange(existingValues);
                    await _context.SaveChangesAsync(cancellationToken);
                }

                var existingResult = await _context.Results
                    .FirstOrDefaultAsync(r => r.FileName == file.FileName, cancellationToken);

                if (existingResult != null)
                {
                    _context.Results.Remove(existingResult);
                    await _context.SaveChangesAsync(cancellationToken);
                }

                // 6. Сохранение новых данных
                var dataValues = records.Select(r => new DataValue
                {
                    FileName = file.FileName,
                    Date = r.Date,
                    ExecutionTime = r.ExecutionTime,
                    Value = r.Value,
                    UploadDate = DateTime.UtcNow
                }).ToList();

                await _context.Values.AddRangeAsync(dataValues, cancellationToken);
                await _context.SaveChangesAsync(cancellationToken);

                // 7. Расчет интегральных результатов
                var values = records.Select(r => r.Value).ToList();
                values.Sort();

                var result = new ProcessingResult
                {
                    FileName = file.FileName,
                    TimeDeltaSeconds = (records.Max(r => r.Date) - records.Min(r => r.Date)).TotalSeconds,
                    MinDate = records.Min(r => r.Date),
                    AvgExecutionTime = records.Average(r => r.ExecutionTime),
                    AvgValue = records.Average(r => r.Value),
                    MedianValue = CalculateMedian(values),
                    MaxValue = records.Max(r => r.Value),
                    MinValue = records.Min(r => r.Value),
                    ProcessedAt = DateTime.UtcNow
                };

                await _context.Results.AddAsync(result, cancellationToken);
                await _context.SaveChangesAsync(cancellationToken);

                // 8. Коммит транзакции
                await transaction.CommitAsync(cancellationToken);

                _logger.LogInformation("File {FileName} processed successfully. Rows: {RowCount}",
                    file.FileName, records.Count);

                return new FileProcessingResult
                {
                    Success = true,
                    Result = new ProcessingResultDto
                    {
                        FileName = result.FileName,
                        TimeDeltaSeconds = result.TimeDeltaSeconds,
                        MinDate = result.MinDate,
                        AvgExecutionTime = result.AvgExecutionTime,
                        AvgValue = result.AvgValue,
                        MedianValue = result.MedianValue,
                        MaxValue = result.MaxValue,
                        MinValue = result.MinValue
                    }
                };
            }
            catch (Exception ex)
            {
                await transaction.RollbackAsync(cancellationToken);
                _logger.LogError(ex, "Error processing file {FileName}", file?.FileName);

                return new FileProcessingResult
                {
                    Success = false,
                    ErrorMessage = $"Processing error: {ex.Message}"
                };
            }
        }

        /// <summary>
        /// Ручной парсинг CSV файла
        /// </summary>
        private List<CsvRecord> ParseCsvFileManually(IFormFile file)
        {
            var records = new List<CsvRecord>();
            var rowNumber = 0;

            using (var reader = new StreamReader(file.OpenReadStream()))
            {
                // Проверяем заголовок
                var headerLine = reader.ReadLine();
                rowNumber++;

                if (string.IsNullOrEmpty(headerLine))
                    throw new FormatException("CSV file is empty");

                // Проверяем заголовок (необязательно, но хорошо для валидации)
                var expectedHeader = "Date;ExecutionTime;Value";
                if (!headerLine.Equals(expectedHeader, StringComparison.OrdinalIgnoreCase))
                {
                    _logger.LogWarning("CSV header doesn't match expected format. Expected: {Expected}, Got: {Actual}",
                        expectedHeader, headerLine);
                    // Можно пропустить, если файл может иметь другой регистр или пробелы
                }

                // Читаем данные
                while (!reader.EndOfStream)
                {
                    var line = reader.ReadLine();
                    rowNumber++;

                    // Пропускаем пустые строки
                    if (string.IsNullOrWhiteSpace(line))
                        continue;

                    // Разделяем строку по точке с запятой
                    var parts = line.Split(';');

                    // Проверяем количество столбцов
                    if (parts.Length != 3)
                        throw new FormatException($"Invalid CSV format at row {rowNumber}. Expected 3 columns separated by ';', got {parts.Length}. Line: '{line}'");

                    try
                    {
                        var record = new CsvRecord
                        {
                            // Парсим дату с учетом нашего формата
                            Date = ParseCustomDateTime(parts[0].Trim()),
                            // Парсим числа с учетом культуры (точка как разделитель дробной части)
                            ExecutionTime = ParseDouble(parts[1].Trim(), rowNumber, "ExecutionTime"),
                            Value = ParseDouble(parts[2].Trim(), rowNumber, "Value")
                        };

                        records.Add(record);
                    }
                    catch (Exception ex)
                    {
                        throw new FormatException($"Error parsing row {rowNumber}: {ex.Message}");
                    }
                }
            }

            return records;
        }

        /// <summary>
        /// Парсинг чисел с плавающей точкой
        /// </summary>
        private double ParseDouble(string value, int rowNumber, string fieldName)
        {
            if (string.IsNullOrWhiteSpace(value))
                throw new FormatException($"Row {rowNumber}: {fieldName} is empty");

            // Убираем лишние пробелы
            value = value.Trim();

            // Пробуем парсить с разными разделителями
            if (double.TryParse(value, NumberStyles.Any, CultureInfo.InvariantCulture, out var result))
                return result;

            // Пробуем с текущей культурой
            if (double.TryParse(value, NumberStyles.Any, CultureInfo.CurrentCulture, out result))
                return result;

            // Пробуем заменить запятую на точку
            var normalizedValue = value.Replace(',', '.');
            if (double.TryParse(normalizedValue, NumberStyles.Any, CultureInfo.InvariantCulture, out result))
                return result;

            throw new FormatException($"Row {rowNumber}: Cannot parse {fieldName} value '{value}' as number");
        }

        /// <summary>
        /// Парсинг даты в формате ГГГГ-ММ-ДДTчч-мм-сс.ммммZ
        /// Пример: 2024-01-15T10-30-00.1234Z
        /// </summary>
        private DateTime ParseCustomDateTime(string dateString)
        {
            if (string.IsNullOrWhiteSpace(dateString))
                throw new FormatException("Date string is empty");

            dateString = dateString.Trim();

            // Убираем 'Z' в конце если есть
            if (dateString.EndsWith("Z", StringComparison.OrdinalIgnoreCase))
                dateString = dateString[..^1];

            // Проверяем, что есть разделитель T
            if (!dateString.Contains('T'))
                throw new FormatException($"Invalid date format: missing 'T' separator. Got: {dateString}");

            // Разделяем на дату и время
            var parts = dateString.Split('T');
            if (parts.Length != 2)
                throw new FormatException($"Invalid date format: expected exactly one 'T' separator. Got: {dateString}");

            var datePart = parts[0];
            var timePart = parts[1];

            // Проверяем формат даты
            if (!IsValidDate(datePart))
                throw new FormatException($"Invalid date part: {datePart}. Expected format: yyyy-MM-dd");

            // Время использует дефисы вместо двоеточий, заменяем их
            // Формат времени: чч-мм-сс.мммм
            timePart = timePart.Replace('-', ':');

            // Теперь время в формате: чч:мм:сс.мммм
            var normalizedDateTime = $"{datePart} {timePart}";

            // Пробуем парсить с миллисекундами (4 знака после точки)
            if (DateTime.TryParseExact(normalizedDateTime,
                "yyyy-MM-dd HH:mm:ss.ffff",
                CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
                out var result))
            {
                return result;
            }

            // Пробуем парсить с 3 знаками
            if (DateTime.TryParseExact(normalizedDateTime,
                "yyyy-MM-dd HH:mm:ss.fff",
                CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
                out result))
            {
                return result;
            }

            // Пробуем парсить с 1-2 знаками
            if (DateTime.TryParseExact(normalizedDateTime,
                "yyyy-MM-dd HH:mm:ss.ff",
                CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
                out result))
            {
                return result;
            }

            // Пробуем стандартный парсинг как последний вариант
            if (DateTime.TryParse(dateString, CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
                out result))
            {
                return result;
            }

            throw new FormatException($"Cannot parse date: {dateString}. Expected format: yyyy-MM-ddTHH-mm-ss.ffffZ");
        }

        /// <summary>
        /// Проверка формата даты
        /// </summary>
        private bool IsValidDate(string datePart)
        {
            // Простая проверка формата yyyy-MM-dd
            if (datePart.Length != 10)
                return false;

            if (datePart[4] != '-' || datePart[7] != '-')
                return false;

            // Проверяем что все остальные символы цифры
            foreach (var i in new[] { 0, 1, 2, 3, 5, 6, 8, 9 })
            {
                if (!char.IsDigit(datePart[i]))
                    return false;
            }

            return true;
        }

        /// <summary>
        /// Расчет медианы
        /// </summary>
        private static double CalculateMedian(List<double> values)
        {
            if (values.Count == 0)
                return 0;

            var mid = values.Count / 2;

            if (values.Count % 2 == 0)
                return (values[mid - 1] + values[mid]) / 2.0;
            else
                return values[mid];
        }
    }

    // Класс для представления строки CSV
    public class CsvRecord
    {
        public DateTime Date { get; set; }
        public double ExecutionTime { get; set; }
        public double Value { get; set; }
    }

    // DTO для передачи результата
    public class ProcessingResultDto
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