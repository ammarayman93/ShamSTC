using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using MySqlConnector;

namespace ISPSystem.Services
{
    /// <summary>
    /// حياة التطبيق = اتصال قاعدة بيانات يعمل، لا عمر آخر نسخة احتياطية.
    /// يُقرأ على /health، وحكم النسخ انتقل إلى /health/backup.
    /// </summary>
    public class DatabaseHealthCheck : IHealthCheck
    {
        private readonly string _connectionString;

        public DatabaseHealthCheck(IConfiguration configuration)
        {
            _connectionString = configuration.GetConnectionString("DefaultConnection") ?? string.Empty;
        }

        public async Task<HealthCheckResult> CheckHealthAsync(
            HealthCheckContext context, CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrWhiteSpace(_connectionString))
                return HealthCheckResult.Unhealthy("لا يوجد ConnectionStrings:DefaultConnection.");

            try
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                timeout.CancelAfter(TimeSpan.FromSeconds(3));

                await using var conn = new MySqlConnection(_connectionString);
                await conn.OpenAsync(timeout.Token);

                await using var cmd = conn.CreateCommand();
                cmd.CommandText = "SELECT VERSION(), DATABASE()";
                await using var reader = await cmd.ExecuteReaderAsync(timeout.Token);
                if (!await reader.ReadAsync(timeout.Token))
                    return HealthCheckResult.Unhealthy("الاتتحان لم يرجع صفوف.");

                return HealthCheckResult.Healthy(
                    $"MySQL {reader.GetString(0)} / {reader.GetString(1)}",
                    new Dictionary<string, object>
                    {
                        ["server"] = reader.GetString(0),
                        ["database"] = reader.GetString(1),
                    });
            }
            catch (OperationCanceledException)
            {
                return HealthCheckResult.Unhealthy("مهلة 3 ثوانٍ على اتصال MySQL.");
            }
            catch (Exception ex)
            {
                return HealthCheckResult.Unhealthy(ex.Message);
            }
        }
    }
}
