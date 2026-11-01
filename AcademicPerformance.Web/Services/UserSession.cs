using System.Security.Cryptography;
using AcademicPerformance.Application.Services;
using Microsoft.AspNetCore.Components.Server.ProtectedBrowserStorage;

namespace AcademicPerformance.Web.Services;

/// <summary>What is kept in session storage: who is logged in and when they entered their password.</summary>
public sealed record StoredSession(int UserId, DateTime IssuedAtUtc);

/// <summary>
/// Keeps the logged-in user in encrypted per-tab session storage so a page refresh
/// (which starts a new circuit and a new scoped AppState) does not log the user out.
/// Sessions older than <see cref="AppState.SessionLifetime"/> are not restored.
/// </summary>
public class UserSession
{
    // Renamed from "ap-user" (which held only the user id) so old entries without an issue time are ignored.
    private const string Key = "ap-session";
    private readonly ProtectedSessionStorage _storage;
    private readonly AppState _state;

    public UserSession(ProtectedSessionStorage storage, AppState state)
    {
        _storage = storage;
        _state = state;
    }

    public async Task SaveAsync()
    {
        if (_state.CurrentUser != null && _state.SessionIssuedAtUtc is { } issued)
            await _storage.SetAsync(Key, new StoredSession(_state.CurrentUser.Id, issued));
    }

    public async Task RestoreAsync()
    {
        if (_state.CurrentUser != null) return;
        try
        {
            var result = await _storage.GetAsync<StoredSession>(Key);
            if (result.Success && (result.Value == null || !_state.RestoreUser(result.Value.UserId, result.Value.IssuedAtUtc)))
                await ClearAsync();
        }
        catch (CryptographicException)
        {
            // Data-protection keys changed (e.g. app restarted on another machine); start fresh.
            await ClearAsync();
        }
    }

    public async Task ClearAsync() => await _storage.DeleteAsync(Key);
}
