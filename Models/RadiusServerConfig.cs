namespace ISPSystem.Models
{
    public class RadiusServerConfig
    {
        public string Host { get; set; } = "127.0.0.1";
        public int Port { get; set; } = 1812;
        public int AcctPort { get; set; } = 1813;

        /// <summary>منفذ CoA/Disconnect (RAS). يُضبط من RadiusServer:CoAPort</summary>
        public int CoAPort { get; set; } = 3799;

        // لا قيمة افتراضية للسر: يأتي من متغيّر البيئة RadiusServer__Secret فقط.
        public string Secret { get; set; }
        public int Timeout { get; set; } = 5;
        public int Retries { get; set; } = 3;
    }
}
