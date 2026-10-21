using System.Security.Cryptography;
using AcademicPerformance.Application.Services;
using Microsoft.AspNetCore.Components.Server.ProtectedBrowserStorage;

namespace AcademicPerformance.Web.Services;

/// <summary>
/// Keeps the logged-in user id in encrypted per-tab session storage so a page refresh
/// (which starts a new circuit and a new scoped AppState) does not log the user out.
/// </summary>
public class UserSession
{
    private const string Key = "ap-user";
    private readonly ProtectedSessionStorage _storage;
    private readonly AppState _state;

    public UserSession(ProtectedSessionStorage storage, AppState state)
    {
        _storage = storage;
        _state = state;
    }

    public async Task SaveAsync()
    {
        if (_state.CurrentUser != null) await _storage.SetAsync(Key, _state.CurrentUser.Id);
    }

    public async Task RestoreAsync()
    {
        if (_state.CurrentUser != null) return;
        try
        {
            var result = await _storage.GetAsync<int>(Key);
            if (result.Success && !_state.RestoreUser(result.Value)) await ClearAsync();
        }
        catch (CryptographicException)
        {
            // Data-protection keys changed (e.g. app restarted on another machine); start fresh.
            await ClearAsync();
        }
    }

    public async Task ClearAsync() => await _storage.DeleteAsync(Key);
}
