using System.Security.Claims;
using System.Security.Cryptography;
using Microsoft.AspNetCore.Identity;
using SafeTransfer_API.Crypto;
using SafeTransfer_API.Data;
using SafeTransfer_API.Dtos;
using SafeTransfer_API.DTOs;
using SafeTransfer_API.Interfaces;
using SafeTransfer_API.Models;
using Microsoft.EntityFrameworkCore;

namespace SafeTransfer_API.Services;

public class AuthService : IAuthService
{
    private readonly UserManager<AppUser> _userManager;
    private readonly SignInManager<AppUser> _signInManager;
    private readonly ILogger<AuthService> _logger;
    private readonly IWebHostEnvironment _env;
    private readonly AppDbContext _db;
    private readonly ILocalFileStorage _storage;
    private readonly PrivateKeyCache _keys;

    public AuthService(UserManager<AppUser> userManager, SignInManager<AppUser> signInManager,  ILogger<AuthService> logger,  IWebHostEnvironment env, AppDbContext db, ILocalFileStorage storage, PrivateKeyCache keys)
    {
        _storage = storage;
        _keys = keys;
        _userManager = userManager;
        _signInManager = signInManager;
        _logger = logger;
        _env = env;
        _db = db;
    }

    public async Task DeleteAccountAsync(AppUser user)
    {
        var storageKeys = await _db.FileCopies
            .Where(c => c.UserId == user.Id || c.StoredFile.OwnerId == user.Id)
            .Select(c => c.StorageKey)
            .ToListAsync();
        await _db.FileCopies.Where(c => c.UserId == user.Id).ExecuteDeleteAsync();
        await _db.RecipientUsers.Where(r => r.UserId == user.Id).ExecuteDeleteAsync();
        await _db.StoredFiles.Where(f => f.OwnerId == user.Id).ExecuteDeleteAsync();
        await _db.UploadBatches.Where(b => b.OwnerId == user.Id).ExecuteDeleteAsync();
        

        foreach (var key in storageKeys)
            await _storage.DeleteAsync(key, CancellationToken.None);

        await LogoutAsync();
        await _userManager.DeleteAsync(user);
    }

    public async Task<ServiceResult<TemporaryAccount>> CreateTemporaryAccountAsync(string email)
    {
        var user = new AppUser
        {
            UserName = email,
            Email = email,
            DisplayName = email.Split('@')[0],
            CreatedAt = DateTime.UtcNow
        };
        var password = GenerateTemporaryPassword();
        CreateKeys(user, password);
        var result = await _userManager.CreateAsync(user, password);
        if (!result.Succeeded)
            return ServiceResult<TemporaryAccount>.Invalid(string.Join(" ", result.Errors.Select(e => e.Description)));
        
        if (_env.IsDevelopment())
            _logger.LogInformation("Temporary account {Email} created with password {Password}", email, password);

        return ServiceResult<TemporaryAccount>.Ok(new TemporaryAccount(user,password));
    }

    private static string GenerateTemporaryPassword()
    {
        const string chars = "ABCDEFGHJKLMNPQRSTUVWXYZabcdefghijkmnopqrstuvwxyz23456789";
        return RandomNumberGenerator.GetString(chars, 16) + "-a1A";
    }

    public async Task<IdentityResult> RegisterAsync(RegisterRequest request)
    {
        var user = new AppUser
        {
            Email = request.Email,
            CreatedAt = DateTime.UtcNow,
            UserName = request.Email,
            DisplayName = request.DisplayName,
        };
        var privateKey = CreateKeys(user, request.Password);
        
        var result = await _userManager.CreateAsync(user, request.Password);
        
        if (result.Succeeded)
        {
            await _signInManager.SignInAsync(user, isPersistent: false);
            _keys.Store(user.Id, privateKey);
        }
        
        return result;
    }

    public async Task<SignInResult> LogInAsync(LoginRequest request)
    {
        var result = await _signInManager.PasswordSignInAsync(request.Email, request.Password, isPersistent: false,
            lockoutOnFailure: true);

        if (result.Succeeded)
            await UnlockKeysAsync((await _userManager.FindByEmailAsync(request.Email))!, request.Password);
        
        return result;
    }
    
    public Task LogoutAsync()
    {
        var userId = _signInManager.Context.User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (userId is not null)
            _keys.Remove(userId);
        return _signInManager.SignOutAsync();
    }

    public async Task<IdentityResult> ChangePasswordAsync(AppUser user, ChangePasswordRequest request)
    {
        if (PrivateKeyLock.IsLocked(user))
        {
            byte[] privateKey;
            try
            {
                privateKey = PrivateKeyLock.Unlock(user, request.CurrentPassword);
            }
            catch (CryptographicException)
            {
                return IdentityResult.Failed(new IdentityError { Description = "Incorrect password." });
            }
            PrivateKeyLock.Lock(user, privateKey, request.NewPassword);
        }

        var result = await _userManager.ChangePasswordAsync(user, request.CurrentPassword, request.NewPassword);

        if (result.Succeeded)
            await _signInManager.RefreshSignInAsync(user);
        else
            await _db.Entry(user).ReloadAsync();
        
        return result;
    }

    private static byte[] CreateKeys(AppUser user, string password)
    {
        var (publicKey, privateKey) = FileHelper.KeyToBytes(new Key());
        user.RingLwePublicKey = publicKey;
        PrivateKeyLock.Lock(user, privateKey, password);
        return privateKey;
    }

    private async Task UnlockKeysAsync(AppUser user, string password)
    {
        byte[] privateKey;
        if (user.EncryptedPrivateKey is null)
        {
            privateKey = CreateKeys(user, password);
            await _userManager.UpdateAsync(user);
        }
        else if (!PrivateKeyLock.IsLocked(user))
        {
            privateKey = user.EncryptedPrivateKey;
            PrivateKeyLock.Lock(user, privateKey, password);
            await _userManager.UpdateAsync(user);
        }
        else
        {
            privateKey = PrivateKeyLock.Unlock(user, password);
        }

        _keys.Store(user.Id, privateKey);
    }
}