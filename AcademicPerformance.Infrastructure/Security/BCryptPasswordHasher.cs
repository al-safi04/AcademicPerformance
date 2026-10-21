using AcademicPerformance.Domain.Interfaces;

namespace AcademicPerformance.Infrastructure.Security;

public class BCryptPasswordHasher : IPasswordHasher
{
    private const int WorkFactor = 11;

    public string Hash(string password) => BCrypt.Net.BCrypt.HashPassword(password, WorkFactor);

    public bool Verify(string password, string hash)
    {
        // Accounts created before hashing was introduced still hold plain text; AppState rehashes them on login.
        if (NeedsRehash(hash)) return password == hash;
        try { return BCrypt.Net.BCrypt.Verify(password, hash); }
        catch (BCrypt.Net.SaltParseException) { return false; }
    }

    public bool NeedsRehash(string hash) => !hash.StartsWith("$2");
}
