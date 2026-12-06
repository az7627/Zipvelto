using System.ComponentModel;
using System.IO;
using System.Windows;
using Zipvelto.Core;

namespace Zipvelto;

internal static class ArchiveDialogs
{
    public static bool IsOperationError(Exception error) =>
        error is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException
            or InvalidOperationException or Win32Exception;

    public static async Task<(T Result, string? Password)> WithPasswordAsync<T>(
        Window owner, Func<string?, Task<T>> action, string? password, CancellationToken token)
    {
        while (true)
        {
            token.ThrowIfCancellationRequested();
            var candidate = password;
            try
            {
                return (await Task.Run(() => action(candidate), token), candidate);
            }
            catch (ArchivePasswordException)
            {
                token.ThrowIfCancellationRequested();
                var dialog = new PasswordWindow(password is not null) { Owner = owner };
                if (dialog.ShowDialog() != true)
                    throw new OperationCanceledException();
                password = dialog.Password;
            }
        }
    }
}
