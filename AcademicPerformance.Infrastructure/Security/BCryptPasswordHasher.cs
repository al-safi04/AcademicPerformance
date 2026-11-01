using AcademicPerformance.Domain.Interfaces;

namespace AcademicPerformance.Infrastructure.Security;

public class BCryptPasswordHasher : IPasswordHasher
{
    private const int WorkFactor = 11;

    public string Hash(string password) => BCrypt.Net.BCrypt.HashPassword(password, WorkFactor);

    public bool Verify(string password, string hash)
    {
        // Every stored password is a BCrypt hash; anything else (empty, corrupted) simply never matches.
        try { return BCrypt.Net.BCrypt.Verify(password, hash); }
        catch (Exception ex) when (ex is BCrypt.Net.SaltParseException or ArgumentException) { return false; }
    }
}
