namespace ISPSystem.DTOs
{
    public class CreateSaleDto
    {
        public int ProductId { get; set; }
        public decimal Quantity { get; set; }
        public decimal? UnitSellPrice { get; set; }
        public int? ClientId { get; set; }
        public string ClientName { get; set; }
        public string SerialNumber { get; set; }
        public string Notes { get; set; }

        /// <summary>null = المستودع الرئيسي</summary>
        public int? WarehouseId { get; set; }
    }
}