// backend/DTOs/RadiusDto.cs
namespace ISPSystem.DTOs
{
    public class RadiusAuthenticateDto
    {
        public string Username { get; set; } = string.Empty;
        public string Password { get; set; } = string.Empty;
        public string NasIp { get; set; } = string.Empty;
        public string MacAddress { get; set; } = string.Empty;
    }
}