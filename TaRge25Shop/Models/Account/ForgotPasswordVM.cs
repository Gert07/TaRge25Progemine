using Microsoft.AspNetCore.Mvc;
using System.ComponentModel.DataAnnotations;

namespace TaRge25Shop.Models.Account
{
    public class ForgotPasswordVM 
    {
        [Required]
        [EmailAddress]
        public string Email { get; set; } = string.Empty;
    }
}