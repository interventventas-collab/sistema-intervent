using System.Security.Claims;
using Api.Data;
using Microsoft.EntityFrameworkCore;

namespace Api.Services;

/// <summary>2026-12-17: usuario "Depósito puro" = tiene el permiso "deposito" y NO "cafe" ni "oficina" (misma
/// regla que el menú y el chat). Puede cargar café y crear variedades de crudo, pero no corregir cantidades ni cambiar o quitar variedades.</summary>
public static class DepositoPuro
{
    public static async Task<bool> EsDepositoPuroAsync(this AppDbContext db, ClaimsPrincipal quien)
    {
        var idStr = quien.FindFirst(ClaimTypes.NameIdentifier)?.Value ?? quien.FindFirst("sub")?.Value;
        if (!int.TryParse(idStr, out var uid)) return false;
        var user = await db.Users.AsNoTracking().Include(u => u.RoleNav).FirstOrDefaultAsync(u => u.Id == uid);
        if (user is null || string.Equals(user.RoleNav?.Name ?? user.Role, "admin", StringComparison.OrdinalIgnoreCase)) return false;
        var perms = await db.RolePermissions.AsNoTracking()
            .Where(rp => rp.RoleId == user.RoleId).Select(rp => rp.MenuKey).ToListAsync();
        return perms.Contains("deposito") && !perms.Contains("cafe") && !perms.Contains("oficina");
    }
}
