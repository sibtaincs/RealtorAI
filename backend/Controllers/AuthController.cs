using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using RealEstateAI.Api.Dtos;
using RealEstateAI.Api.Models;
using RealEstateAI.Api.Services;

namespace RealEstateAI.Api.Controllers;

[ApiController]
[Route("api/[controller]")]
public class AuthController : ControllerBase
{
    private readonly UserManager<ApplicationUser> _users;
    private readonly ITokenService _tokens;
    private readonly IEmailSender _email;

    public AuthController(UserManager<ApplicationUser> users, ITokenService tokens, IEmailSender email)
    {
        _users = users;
        _tokens = tokens;
        _email = email;
    }

    [HttpPost("register")]
    public async Task<IActionResult> Register(RegisterDto input)
    {
        if (await _users.FindByEmailAsync(input.Email) is not null)
            return BadRequest(new { message = "Email is already registered." });

        var user = new ApplicationUser
        {
            UserName = input.Email,
            Email = input.Email,
            FullName = input.FullName,
            AgencyName = input.AgencyName
        };

        var result = await _users.CreateAsync(user, input.Password);
        if (!result.Succeeded)
            return BadRequest(new { errors = result.Errors.Select(e => e.Description).ToList() });

        await _users.AddToRoleAsync(user, "Agent");
        return Ok(await BuildAuthResponse(user));
    }

    [EnableRateLimiting("auth-login")]
    [HttpPost("login")]
    public async Task<IActionResult> Login(LoginDto input)
    {
        var user = await _users.FindByEmailAsync(input.Email);
        if (user is null || !await _users.CheckPasswordAsync(user, input.Password))
            return Unauthorized(new { message = "Invalid email or password." });

        return Ok(await BuildAuthResponse(user));
    }

    [AllowAnonymous]
    [EnableRateLimiting("auth-login")]
    [HttpPost("forgot-password")]
    public async Task<IActionResult> ForgotPassword(ForgotPasswordDto input)
    {
        // Always return success to avoid email enumeration.
        var user = await _users.FindByEmailAsync(input.Email);
        if (user is not null)
        {
            var token = await _users.GeneratePasswordResetTokenAsync(user);
            try
            {
                await _email.SendAsync(
                    input.Email,
                    "RealEstateAI — Password reset code",
                    $"Assalam-o-Alaikum {user.FullName},\n\n" +
                    $"Your password reset code is: {token}\n" +
                    "Use this code on the reset password page to set a new password.\n" +
                    "If you didn't request this, you can safely ignore this email.\n\n" +
                    "— RealEstateAI"
                );
            }
            catch
            {
                // SMTP down or misconfigured: still return generic success to avoid enumeration.
            }
        }

        return Ok(new { message = "If an account exists for this email, a reset code has been sent." });
    }

    [AllowAnonymous]
    [EnableRateLimiting("auth-login")]
    [HttpPost("reset-password")]
    public async Task<IActionResult> ResetPassword(ResetPasswordDto input)
    {
        var user = await _users.FindByEmailAsync(input.Email);
        if (user is null) return Ok(new { message = "If an account exists for this email, a reset code has been sent." });

        var result = await _users.ResetPasswordAsync(user, input.Token, input.Password);
        if (!result.Succeeded)
            return BadRequest(new { errors = result.Errors.Select(e => e.Description).ToList() });

        return Ok(new { message = "Password reset kar diya gaya. Naye password se login karein." });
    }

    [Authorize]
    [HttpGet("me")]
    public async Task<IActionResult> Me()
    {
        var user = await _users.GetUserAsync(User);
        if (user is null) return Unauthorized();
        return Ok(await BuildAuthResponse(user));
    }

    private async Task<AuthResponseDto> BuildAuthResponse(ApplicationUser user)
    {
        var roles = await _users.GetRolesAsync(user);
        return new AuthResponseDto(user.Id, _tokens.CreateToken(user, roles), user.Email!, user.FullName, roles.ToArray(), user.ApprovalStatus.ToString());
    }
}
