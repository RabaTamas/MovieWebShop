using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Text;
using AutoMapper;
using Google.Apis.Auth;
using MassTransit;
using Microsoft.AspNetCore.Identity;
using Microsoft.IdentityModel.Tokens;
using MovieShop.Contracts.Events;
using MovieShop.UserService.Constants;
using MovieShop.UserService.DTOs;
using MovieShop.UserService.Models;

namespace MovieShop.UserService.Services;

/// <summary>
/// Ez az EGYETLEN hely az egész rendszerben, ahol JWT token keletkezik.
/// A többi service csak validál — ugyanazzal a szimmetrikus kulccsal, de
/// kiállítani egyikük sem tud.
///
/// A metódusok viselkedése és üzenetei a monolit AuthService-ével egyeznek;
/// a különbség csak a UserChanged események publikálása.
/// </summary>
public class AuthService : IAuthService
{
    private readonly UserManager<User> _userManager;
    private readonly RoleManager<IdentityRole<int>> _roleManager;
    private readonly IMapper _mapper;
    private readonly IConfiguration _configuration;
    private readonly IPublishEndpoint _publishEndpoint;
    private readonly Func<string, GoogleJsonWebSignature.ValidationSettings, Task<GoogleJsonWebSignature.Payload>> _validateGoogleToken;

    /// <param name="validateGoogleToken">
    /// A Google ID-token ellenőrzése. Alapértelmezés a Google könyvtárának
    /// ellenőrzője; a tesztek ezen keresztül adnak meg ismert tartalmú tokent.
    /// </param>
    public AuthService(
        UserManager<User> userManager,
        RoleManager<IdentityRole<int>> roleManager,
        IMapper mapper,
        IConfiguration configuration,
        IPublishEndpoint publishEndpoint,
        Func<string, GoogleJsonWebSignature.ValidationSettings, Task<GoogleJsonWebSignature.Payload>>? validateGoogleToken = null)
    {
        _userManager = userManager;
        _roleManager = roleManager;
        _mapper = mapper;
        _configuration = configuration;
        _publishEndpoint = publishEndpoint;
        _validateGoogleToken = validateGoogleToken ?? GoogleJsonWebSignature.ValidateAsync;
    }

    public async Task<AuthResultDto> RegisterAsync(UserRegisterDto registerDto)
    {
        var existingUser = await _userManager.FindByEmailAsync(registerDto.Email);
        if (existingUser != null)
            throw new ApplicationException("Email is already registered");

        var user = new User
        {
            UserName = registerDto.Name,
            Email = registerDto.Email,
            EmailConfirmed = true
        };

        var result = await _userManager.CreateAsync(user, registerDto.Password);
        if (!result.Succeeded)
        {
            var errors = string.Join(", ", result.Errors.Select(e => e.Description));
            throw new ApplicationException($"Failed to create user: {errors}");
        }

        if (!await _roleManager.RoleExistsAsync(UserRoles.User))
            await _roleManager.CreateAsync(new IdentityRole<int>(UserRoles.User));

        await _userManager.AddToRoleAsync(user, UserRoles.User);

        // Az Auction, Catalog és Order Service ebből tölti fel a UserSnapshot tábláját
        await PublishUserChangedAsync(user);

        var roles = await _userManager.GetRolesAsync(user);

        // A monolit regisztrációkor nem tölti ki a UserDto.Role mezőt (a leképezés
        // ignorálja) — a szerepkör a tokenben van. A válasz ezzel azonos.
        return new AuthResultDto
        {
            Token = GenerateJwtToken(user, roles),
            User = _mapper.Map<UserDto>(user),
            TokenExpiration = DateTime.UtcNow.AddDays(7)
        };
    }

    public async Task<AuthResultDto> LoginAsync(UserLoginDto loginDto)
    {
        var user = await _userManager.FindByEmailAsync(loginDto.Email);

        if (user == null)
            throw new ApplicationException("Invalid email or password");

        // Az Identity zárolása (alapértelmezés: 5 hibás próbálkozás után 5 perc)
        // a jelszó próbálgatását korlátozza
        if (await _userManager.IsLockedOutAsync(user))
            throw new ApplicationException(LockedOutMessage);

        if (!await _userManager.CheckPasswordAsync(user, loginDto.Password))
        {
            await _userManager.AccessFailedAsync(user);
            throw new ApplicationException("Invalid email or password");
        }

        await _userManager.ResetAccessFailedCountAsync(user);

        // 2FA esetén a jelszó helyessége még nem elég a token kiadásához. A második
        // lépéshez a kliens egy rövid életű, aláírt belépőjegyet kap, amely igazolja,
        // hogy a jelszót már ellenőriztük — a puszta felhasználóazonosító ehhez kevés
        // lenne, mert azzal a jelszó kihagyható volna.
        if (await _userManager.GetTwoFactorEnabledAsync(user))
        {
            return new AuthResultDto
            {
                RequiresTwoFactor = true,
                TwoFactorUserId = GenerateTwoFactorTicket(user)
            };
        }

        var roles = await _userManager.GetRolesAsync(user);
        var userDto = _mapper.Map<UserDto>(user);
        userDto.Role = roles.FirstOrDefault() ?? "";

        return new AuthResultDto
        {
            Token = GenerateJwtToken(user, roles),
            User = userDto,
            TokenExpiration = DateTime.UtcNow.AddDays(7)
        };
    }

    public async Task<AuthResultDto> GoogleLoginAsync(string idToken)
    {
        try
        {
            var settings = new GoogleJsonWebSignature.ValidationSettings
            {
                Audience = new[] { _configuration["Authentication:Google:ClientId"] }
            };

            var payload = await _validateGoogleToken(idToken, settings)
                ?? throw new ApplicationException("Invalid Google token");

            // A fiókot az e-mail-cím alapján párosítjuk, ezért csak a Google által
            // igazolt cím fogadható el — különben egy idegen címmel regisztrált,
            // nem igazolt Google-fiók a cím valódi tulajdonosának fiókjába lépne be.
            if (!payload.EmailVerified)
                throw new ApplicationException("The Google account's email address is not verified");

            var user = await _userManager.FindByEmailAsync(payload.Email);

            if (user == null)
            {
                user = new User
                {
                    UserName = payload.Email.Split('@')[0],
                    Email = payload.Email,
                    EmailConfirmed = true // a Google-fiókok már hitelesítettek
                };

                var createResult = await _userManager.CreateAsync(user);
                if (!createResult.Succeeded)
                {
                    var errors = string.Join(", ", createResult.Errors.Select(e => e.Description));
                    throw new ApplicationException($"Failed to create user: {errors}");
                }

                await _userManager.AddToRoleAsync(user, UserRoles.User);
                await PublishUserChangedAsync(user);
            }

            // A Google-fiók a jelszót helyettesíti, a második faktort nem: bekapcsolt
            // 2FA mellett itt is csak belépőjegy jár, a tokenhez a TOTP-kód is kell.
            // Enélkül a Google-bejelentkezés megkerülné a felhasználó által kért védelmet.
            if (await _userManager.GetTwoFactorEnabledAsync(user))
            {
                return new AuthResultDto
                {
                    RequiresTwoFactor = true,
                    TwoFactorUserId = GenerateTwoFactorTicket(user)
                };
            }

            var roles = await _userManager.GetRolesAsync(user);

            // A monolithoz hasonlóan a Role itt sincs kitöltve a válaszban
            return new AuthResultDto
            {
                Token = GenerateJwtToken(user, roles),
                User = _mapper.Map<UserDto>(user),
                TokenExpiration = DateTime.UtcNow.AddDays(7)
            };
        }
        catch (Exception ex)
        {
            throw new ApplicationException($"Google login failed: {ex.Message}");
        }
    }

    public async Task<bool> AssignRoleAsync(int userId, string role)
    {
        if (!await _roleManager.RoleExistsAsync(role))
            await _roleManager.CreateAsync(new IdentityRole<int>(role));

        var user = await _userManager.FindByIdAsync(userId.ToString());
        if (user == null)
            return false;

        var existingRoles = await _userManager.GetRolesAsync(user);
        await _userManager.RemoveFromRolesAsync(user, existingRoles);
        await _userManager.AddToRoleAsync(user, role);

        return true;
    }

    // ── Kétfaktoros hitelesítés (TOTP, RFC 6238) ──────────────────────────────

    public async Task<TwoFactorSetupDto> GetTwoFactorSetupAsync(int userId)
    {
        var user = await _userManager.FindByIdAsync(userId.ToString())
            ?? throw new ApplicationException("User not found");

        // Bekapcsolt 2FA mellett az új kulcs érvénytelenítené a hitelesítő
        // alkalmazásban tárolt kulcsot, és a felhasználó kizárná magát
        if (await _userManager.GetTwoFactorEnabledAsync(user))
            throw new ApplicationException("Two-factor authentication is already enabled");

        await _userManager.ResetAuthenticatorKeyAsync(user);
        var key = await _userManager.GetAuthenticatorKeyAsync(user)
            ?? throw new ApplicationException("Failed to generate authenticator key");

        var email = user.Email ?? user.UserName ?? "user";
        const string issuer = "MovieShop";
        var uri = $"otpauth://totp/{Uri.EscapeDataString(issuer)}:{Uri.EscapeDataString(email)}" +
                  $"?secret={key}&issuer={Uri.EscapeDataString(issuer)}&algorithm=SHA1&digits=6&period=30";

        return new TwoFactorSetupDto { SharedKey = FormatKey(key), AuthenticatorUri = uri };
    }

    public async Task<IEnumerable<string>> EnableTwoFactorAsync(int userId, string code)
    {
        var user = await _userManager.FindByIdAsync(userId.ToString())
            ?? throw new ApplicationException("User not found");

        if (!await VerifyTotpAsync(user, code))
            throw new ApplicationException("Invalid verification code");

        await _userManager.SetTwoFactorEnabledAsync(user, true);

        var recoveryCodes = await _userManager.GenerateNewTwoFactorRecoveryCodesAsync(user, 8);
        return recoveryCodes ?? Enumerable.Empty<string>();
    }

    public async Task DisableTwoFactorAsync(int userId, string code)
    {
        var user = await _userManager.FindByIdAsync(userId.ToString())
            ?? throw new ApplicationException("User not found");

        if (!await VerifyTotpAsync(user, code))
            throw new ApplicationException("Invalid verification code");

        await _userManager.SetTwoFactorEnabledAsync(user, false);
        await _userManager.ResetAuthenticatorKeyAsync(user);
    }

    /// <summary>
    /// A bejelentkezés második lépése. A <paramref name="twoFactorTicket"/> az első
    /// lépésben, helyes jelszó után kiadott belépőjegy (a DTO mezőneve a kliens
    /// kompatibilitása miatt maradt TwoFactorUserId). A kód lehet a hitelesítő
    /// alkalmazás hatjegyű kódja vagy egy egyszer használatos helyreállító kód.
    /// </summary>
    public async Task<AuthResultDto> TwoFactorLoginAsync(string twoFactorTicket, string code)
    {
        var userId = ValidateTwoFactorTicket(twoFactorTicket)
            ?? throw new ApplicationException("The sign-in session has expired. Please sign in again.");

        var user = await _userManager.FindByIdAsync(userId)
            ?? throw new ApplicationException("User not found");

        if (await _userManager.IsLockedOutAsync(user))
            throw new ApplicationException(LockedOutMessage);

        var codeValid = await VerifyTotpAsync(user, code)
            || (await _userManager.RedeemTwoFactorRecoveryCodeAsync(user, code.Trim())).Succeeded;

        if (!codeValid)
        {
            // A hatjegyű kód próbálgatását is a zárolás korlátozza
            await _userManager.AccessFailedAsync(user);
            throw new ApplicationException("Invalid authentication code");
        }

        await _userManager.ResetAccessFailedCountAsync(user);

        var roles = await _userManager.GetRolesAsync(user);
        var userDto = _mapper.Map<UserDto>(user);
        userDto.Role = roles.FirstOrDefault() ?? "";

        return new AuthResultDto
        {
            Token = GenerateJwtToken(user, roles),
            User = userDto,
            TokenExpiration = DateTime.UtcNow.AddDays(7)
        };
    }

    public async Task<bool> GetTwoFactorStatusAsync(int userId)
    {
        var user = await _userManager.FindByIdAsync(userId.ToString())
            ?? throw new ApplicationException("User not found");

        return await _userManager.GetTwoFactorEnabledAsync(user);
    }

    // ── Segédmetódusok ────────────────────────────────────────────────────────

    private const string LockedOutMessage = "Too many failed attempts. Please try again in a few minutes.";

    // A belépőjegy saját célközönséget kap: a többi szolgáltatás a MovieShopClient
    // célközönséget várja, így a jegy hozzáférési tokenként sehol nem fogadható el.
    private const string TwoFactorTicketAudience = "MovieShop.TwoFactorLogin";
    private static readonly TimeSpan TwoFactorTicketLifetime = TimeSpan.FromMinutes(5);

    /// <summary>
    /// Rövid életű, aláírt jegy arról, hogy a felhasználó jelszava helyes volt.
    /// Aláírt token és nem szerveroldali állapot, mert a User Service a felhőben
    /// több példányon is futhat — a második lépés bármelyikre befuthat.
    /// </summary>
    private string GenerateTwoFactorTicket(User user)
    {
        var handler = new JwtSecurityTokenHandler();
        return handler.WriteToken(handler.CreateToken(new SecurityTokenDescriptor
        {
            Subject = new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, user.Id.ToString())]),
            Expires = DateTime.UtcNow.Add(TwoFactorTicketLifetime),
            SigningCredentials = new SigningCredentials(new SymmetricSecurityKey(SigningKey()), SecurityAlgorithms.HmacSha256Signature),
            Issuer = _configuration["Jwt:Issuer"],
            Audience = TwoFactorTicketAudience
        }));
    }

    private string? ValidateTwoFactorTicket(string ticket)
    {
        var handler = new JwtSecurityTokenHandler();
        if (string.IsNullOrWhiteSpace(ticket) || !handler.CanReadToken(ticket))
            return null;

        try
        {
            var principal = handler.ValidateToken(ticket, new TokenValidationParameters
            {
                ValidateIssuer = true,
                ValidIssuer = _configuration["Jwt:Issuer"],
                ValidateAudience = true,
                ValidAudience = TwoFactorTicketAudience,
                ValidateLifetime = true,
                ClockSkew = TimeSpan.FromSeconds(30),
                ValidateIssuerSigningKey = true,
                IssuerSigningKey = new SymmetricSecurityKey(SigningKey())
            }, out _);

            return principal.FindFirstValue(ClaimTypes.NameIdentifier);
        }
        catch (Exception ex) when (ex is SecurityTokenException or ArgumentException)
        {
            return null;
        }
    }

    private byte[] SigningKey() => Encoding.ASCII.GetBytes(
        _configuration["Jwt:Key"] ?? throw new InvalidOperationException("JWT Key is not configured"));

    private Task<bool> VerifyTotpAsync(User user, string code)
        => _userManager.VerifyTwoFactorTokenAsync(
            user,
            _userManager.Options.Tokens.AuthenticatorTokenProvider,
            code.Replace(" ", "").Replace("-", ""));

    private async Task PublishUserChangedAsync(User user)
    {
        await _publishEndpoint.Publish(new UserChanged
        {
            UserId = user.Id,
            UserName = user.UserName ?? string.Empty,
            Email = user.Email ?? string.Empty,
            IsDeleted = false
        });
    }

    /// <summary>Base32 kulcs olvasható, négyes csoportokra tördelt formában.</summary>
    private static string FormatKey(string key)
    {
        var result = new StringBuilder();
        for (var i = 0; i < key.Length; i++)
        {
            if (i > 0 && i % 4 == 0) result.Append(' ');
            result.Append(key[i]);
        }
        return result.ToString().ToUpperInvariant();
    }

    private string GenerateJwtToken(User user, IList<string> roles)
    {
        var tokenHandler = new JwtSecurityTokenHandler();
        var key = Encoding.ASCII.GetBytes(
            _configuration["Jwt:Key"] ?? throw new InvalidOperationException("JWT Key is not configured"));

        var claims = new List<Claim>
        {
            new(ClaimTypes.NameIdentifier, user.Id.ToString()),
            new(ClaimTypes.Email, user.Email ?? string.Empty),
            new(ClaimTypes.Name, user.UserName ?? string.Empty)
        };

        claims.AddRange(roles.Select(role => new Claim(ClaimTypes.Role, role)));

        var tokenDescriptor = new SecurityTokenDescriptor
        {
            Subject = new ClaimsIdentity(claims),
            Expires = DateTime.UtcNow.AddDays(7),
            SigningCredentials = new SigningCredentials(
                new SymmetricSecurityKey(key), SecurityAlgorithms.HmacSha256Signature),
            Issuer = _configuration["Jwt:Issuer"],
            Audience = _configuration["Jwt:Audience"]
        };

        return tokenHandler.WriteToken(tokenHandler.CreateToken(tokenDescriptor));
    }
}
