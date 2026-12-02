using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using ISPSystem.Models;
using OfficeOpenXml;
using Microsoft.Extensions.Logging.Abstractions;

namespace ISPSystem.Services
{
    public class ExcelService
    {
        private readonly ILogger<ExcelService> _logger;

        public ExcelService(ILogger<ExcelService> logger = null)
        {
            _logger = logger ?? NullLogger<ExcelService>.Instance;
            // تعيين الترخيص (مطلوب لـ EPPlus)
            ExcelPackage.LicenseContext = LicenseContext.NonCommercial;
        }

        public byte[] ExportClientsToExcel(List<Client> clients)
        {
            try
            {
                using var excelPackage = new ExcelPackage();
                var worksheet = excelPackage.Workbook.Worksheets.Add("Clients");

                // Header
                worksheet.Cells[1, 1].Value = "ID";
                worksheet.Cells[1, 2].Value = "Name";
                worksheet.Cells[1, 3].Value = "Email";
                worksheet.Cells[1, 4].Value = "Phone";
                worksheet.Cells[1, 5].Value = "Status";

                // Data
                for (int i = 0; i < clients.Count; i++)
                {
                    worksheet.Cells[i + 2, 1].Value = clients[i].Id;
                    worksheet.Cells[i + 2, 2].Value = clients[i].FullName;
                    worksheet.Cells[i + 2, 3].Value = clients[i].Email;
                    worksheet.Cells[i + 2, 4].Value = clients[i].Phone;
                    worksheet.Cells[i + 2, 5].Value = clients[i].Status;
                }

                worksheet.Cells.AutoFitColumns();
                return excelPackage.GetAsByteArray();
            }
            catch (Exception ex)
            {
                // صفٌ من صفرٍ بايتٍ يُنزَّلُ كملفٍ «ناجحٍ»: السجلُّ وحدهُ يقولُ إنَّ
                // الملفَ لم يُبنَ، وإلا بقيَ العطلُ في stdout لا يراهُ أحدٌ.
                _logger.LogError(ex, "تعذّرَ بناءُ ملفِ Excel للمشترِكينَ — أُرجِعَ فارغاً.");
                return Array.Empty<byte>();
            }
        }
    }
}