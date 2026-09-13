using System.Security.Cryptography;
using System.Text;

public static class PasswordUtility
{
    public static string Hash(string password)
    {
        if (string.IsNullOrEmpty(password))
            return string.Empty;

        using SHA256 sha256 = SHA256.Create();
        byte[] hashBytes = sha256.ComputeHash(Encoding.UTF8.GetBytes(password));

        StringBuilder builder = new StringBuilder(hashBytes.Length * 2);
        foreach (byte b in hashBytes)
            builder.Append(b.ToString("x2"));

        return builder.ToString();
    }
}
