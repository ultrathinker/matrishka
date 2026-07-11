using System.Security.Cryptography;
using Matrishka.Core;

namespace Matrishka.Cli;

/// <summary>
/// Reads a password from the console with masking. Supports backspace and Escape (clear all).
/// Always returns the entered bytes wrapped in a <see cref="SecureBuffer"/>; never logs them.
/// </summary>
public static class PasswordPrompt
{
    /// <summary>
    /// Prompts for a password. If <paramref name="confirm"/> is true, also prompts for confirmation
    /// and retries until both entries match.
    /// </summary>
    public static SecureBuffer Read(string prompt, bool confirm)
    {
        while (true)
        {
            SecureBuffer first = ReadOne(prompt);
            if (!confirm) return first;

            SecureBuffer second = ReadOne("Confirm: ");
            if (CryptographicOperations.FixedTimeEquals(first.Data, second.Data))
            {
                second.Dispose();
                return first;
            }

            first.Dispose();
            second.Dispose();
            Console.Error.WriteLine("Passwords do not match. Try again.");
        }
    }

    private static SecureBuffer ReadOne(string prompt)
    {
        Console.Write(prompt);
        var chars = new List<char>(64);
        try
        {
            while (true)
            {
                ConsoleKeyInfo k;
                try { k = Console.ReadKey(intercept: true); }
                catch (InvalidOperationException)
                {
                    // Stdin is not a terminal — Console.ReadLine would echo the password.
                    // Refuse instead and tell the caller to use -p / --password.
                    throw new InvalidOperationException(
                        "Cannot read password interactively (stdin is not a terminal). " +
                        "Pass the password explicitly with -p / --password.");
                }

                if (k.Key == ConsoleKey.Enter)
                {
                    Console.WriteLine();
                    break;
                }
                if (k.Key == ConsoleKey.Backspace)
                {
                    if (chars.Count > 0)
                    {
                        chars.RemoveAt(chars.Count - 1);
                        Console.Write("\b \b");
                    }
                    continue;
                }
                if (k.Key == ConsoleKey.Escape)
                {
                    for (int i = 0; i < chars.Count; i++) Console.Write("\b \b");
                    chars.Clear();
                    continue;
                }
                if (char.IsControl(k.KeyChar)) continue;

                chars.Add(k.KeyChar);
                Console.Write('*');
            }

            if (chars.Count == 0)
            {
                throw new InvalidOperationException("Empty password not allowed");
            }

            char[] arr = [.. chars];
            byte[] bytes = System.Text.Encoding.UTF8.GetBytes(arr);
            try
            {
                Array.Clear(arr);
                return new SecureBuffer(bytes);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(bytes);
            }
        }
        finally
        {
            for (int i = 0; i < chars.Count; i++) chars[i] = '\0';
        }
    }
}
