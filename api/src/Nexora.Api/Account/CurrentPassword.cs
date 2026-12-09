using Microsoft.AspNetCore.Identity;
using Nexora.Api.Auth;

namespace Nexora.Api.Account;

/// <summary>
/// Verificación común de la contraseña actual (correo, contraseña y borrado de cuenta). Una contraseña errónea cuenta
/// para el bloqueo de Identity; <c>ChangePasswordAsync</c> por sí solo no lo hace, así que no puede ser la verificación.
/// </summary>
internal static class CurrentPassword
{
    /// <summary>
    /// False si la cuenta está bloqueada (sin comprobar la contraseña: se responde igual que una errónea) o si la contraseña
    /// es errónea (suma un fallo). Si acierta, reinicia el contador de fallos.
    /// </summary>
    public static async Task<bool> VerifyAsync(UserManager<User> users, User user, string password)
    {
        if (await users.IsLockedOutAsync(user)) return false;
        if (!await users.CheckPasswordAsync(user, password))
        {
            await users.AccessFailedAsync(user);
            return false;
        }
        await users.ResetAccessFailedCountAsync(user);
        return true;
    }
}
