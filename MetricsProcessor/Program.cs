using FluentValidation;
using Microsoft.EntityFrameworkCore;
using MetricsProcessor.Data;
using MetricsProcessor.Services;
using MetricsProcessor.Models;
using MetricsProcessor.Validators;

var builder = WebApplication.CreateBuilder(args);

// 1. Добавление сервисов
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen(c =>
{
    c.SwaggerDoc("v1", new() { Title = "Metrics Processor API", Version = "v1" });
});

// 2. Настройка базы данных
builder.Services.AddDbContext<AppDbContext>(options =>
    options.UseNpgsql(builder.Configuration.GetConnectionString("DefaultConnection")));

// 3. Регистрация сервисов
builder.Services.AddScoped<IValidator<CsvRecord>, CsvRecordValidator>();
builder.Services.AddScoped<IFileProcessor, FileProcessor>();

// 4. Настройка CORS
builder.Services.AddCors(options =>
{
    options.AddPolicy("AllowAll", policy =>
    {
        policy.AllowAnyOrigin()
              .AllowAnyMethod()
              .AllowAnyHeader();
    });
});

// 5. Настройка Antiforgery с именем куки для Swagger
builder.Services.AddAntiforgery(options =>
{
    options.Cookie.Name = "XSRF-TOKEN";
    options.HeaderName = "X-XSRF-TOKEN";
});

var app = builder.Build();

// 6. Конфигурация пайплайна
if (app.Environment.IsDevelopment())
{
    app.UseSwagger();
    app.UseSwaggerUI();
}

app.UseCors("AllowAll");
app.UseHttpsRedirection();

// 7. Миграция базы данных
using (var scope = app.Services.CreateScope())
{
    var dbContext = scope.ServiceProvider.GetRequiredService<AppDbContext>();

    try
    {
        // Применяем миграции
        await dbContext.Database.MigrateAsync();

        // Проверяем существование таблиц
        var valuesTableExists = await dbContext.Database.CanConnectAsync();
        if (valuesTableExists)
        {
            // Дополнительная инициализация TimescaleDB если нужно
            try
            {
                // Создаем гипертаблицу для TimescaleDB если она еще не создана
                await dbContext.Database.ExecuteSqlRawAsync(@"
                    DO $$ 
                    BEGIN
                        IF NOT EXISTS (
                            SELECT 1 FROM timescaledb_information.hypertables 
                            WHERE hypertable_name = 'Values'
                        ) THEN
                            PERFORM create_hypertable('""Values""', 'Date');
                        END IF;
                    END $$;
                ");
            }
            catch (Exception ex)
            {
                // Если TimescaleDB не поддерживается, продолжаем без гипертаблицы
                Console.WriteLine($"TimescaleDB hyper table creation skipped: {ex.Message}");
            }
        }
    }
    catch (Exception ex)
    {
        Console.WriteLine($"Database migration error: {ex.Message}");
        throw;
    }
}
// 8. Endpoint 1: Загрузка CSV файла (с отключенным антифоржери)
app.MapPost("/api/files/upload", async (IFormFile file, IFileProcessor processor) =>
{
    var result = await processor.ProcessFileAsync(file);

    if (!result.Success)
        return Results.BadRequest(new { error = result.ErrorMessage });

    return Results.Ok(new
    {
        message = "File processed successfully",
        result = result.Result
    });
})
.DisableAntiforgery() // Отключаем проверку антифоржери для этого эндпоинта
.Accepts<IFormFile>("multipart/form-data")
.Produces(200)
.Produces(400)
.WithName("UploadFile")
.WithOpenApi();

// 9. Endpoint 2: Получение результатов с фильтрами
app.MapPost("/api/results/search", async (ResultsFilter filter, AppDbContext context) =>
{
    var query = context.Results.AsQueryable();

    // Применение фильтров
    if (!string.IsNullOrEmpty(filter.FileName))
        query = query.Where(r => r.FileName.Contains(filter.FileName));

    if (filter.MinDateFrom.HasValue)
        query = query.Where(r => r.MinDate >= filter.MinDateFrom.Value);

    if (filter.MinDateTo.HasValue)
        query = query.Where(r => r.MinDate <= filter.MinDateTo.Value);

    if (filter.AvgValueFrom.HasValue)
        query = query.Where(r => r.AvgValue >= filter.AvgValueFrom.Value);

    if (filter.AvgValueTo.HasValue)
        query = query.Where(r => r.AvgValue <= filter.AvgValueTo.Value);

    if (filter.AvgExecutionTimeFrom.HasValue)
        query = query.Where(r => r.AvgExecutionTime >= filter.AvgExecutionTimeFrom.Value);

    if (filter.AvgExecutionTimeTo.HasValue)
        query = query.Where(r => r.AvgExecutionTime <= filter.AvgExecutionTimeTo.Value);

    // Пагинация
    var totalCount = await query.CountAsync();
    var items = await query
        .OrderByDescending(r => r.ProcessedAt)
        .Skip((filter.Page - 1) * filter.PageSize)
        .Take(filter.PageSize)
        .Select(r => new
        {
            r.Id,
            r.FileName,
            r.TimeDeltaSeconds,
            r.MinDate,
            r.AvgExecutionTime,
            r.AvgValue,
            r.MedianValue,
            r.MaxValue,
            r.MinValue,
            r.ProcessedAt
        })
        .ToListAsync();

    return Results.Ok(new
    {
        items,
        totalCount,
        page = filter.Page,
        pageSize = filter.PageSize,
        totalPages = (int)Math.Ceiling(totalCount / (double)filter.PageSize)
    });
})
.Produces(200)
.WithName("SearchResults")
.WithOpenApi();

// 10. Endpoint 3: Получение последних 10 значений по имени файла
app.MapGet("/api/values/{fileName}/latest", async (string fileName, AppDbContext context) =>
{
    var values = await context.Values
        .Where(v => v.FileName == fileName)
        .OrderByDescending(v => v.Date)
        .Take(10)
        .Select(v => new
        {
            v.Id,
            v.Date,
            v.ExecutionTime,
            v.Value,
            v.UploadDate
        })
        .ToListAsync();

    return Results.Ok(values);
})
.Produces(200)
.WithName("GetLatestValues")
.WithOpenApi();

// 11. Запуск приложения
app.Run();

/*public partial class Program { }*/