using Microsoft.AspNetCore.Identity;

namespace CarInterior.Domain.Identity;

public class ApplicationUser : IdentityUser
{
    public string? SellerId { get; set; }
}