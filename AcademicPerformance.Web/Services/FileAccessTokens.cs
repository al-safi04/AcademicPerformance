using System.Collections.Concurrent;
using System.Security.Cryptography;

namespace AcademicPerformance.Web.Services;

/// <summary>
/// Short-lived, unguessable tokens that let the browser fetch one uploaded file over plain HTTP
/// (e.g. a PDF in an iframe). The /files endpoint runs outside the Blazor circuit and so cannot see
/// the logged-in user; the page issues a token only after its own access checks pass.
/// </summary>
public class FileAccessTokens
{
    private static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(30);
    private readonly ConcurrentDictionary<string, (int FileId, DateTime Expires)> _tokens = new();

    public string Issue(int fileId)
    {
        foreach (var expired in _tokens.Where(t => t.Value.Expires < DateTime.UtcNow).Select(t => t.Key).ToList())
            _tokens.TryRemove(expired, out _);
        var token = Convert.ToHexString(RandomNumberGenerator.GetBytes(24));
        _tokens[token] = (fileId, DateTime.UtcNow + Lifetime);
        return token;
    }

    public bool Validate(string? token, int fileId) =>
        token != null && _tokens.TryGetValue(token, out var t) && t.FileId == fileId && t.Expires >= DateTime.UtcNow;
}
