using Microsoft.EntityFrameworkCore;
using MenuD.Domain;
using MenuD.Infrastructure.Data;

namespace MenuD.Infrastructure.Services;

public record CouponCheck(Coupon Coupon, decimal Discount);

/// <summary>Cupons de desconto do lojista.</summary>
public class CouponService(IDbContextFactory<AppDbContext> dbFactory, TimeProvider? timeProvider = null)
{
    private readonly TimeProvider clock = timeProvider ?? TimeProvider.System;

    public async Task<List<Coupon>> ListAsync(Guid storeId, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        return await db.Coupons.AsNoTracking().Where(c => c.StoreId == storeId)
            .OrderByDescending(c => c.IsActive).ThenBy(c => c.Code).ToListAsync(ct);
    }

    /// <summary>Cupons que este cliente ainda pode usar (valendo hoje e, se for "1 por telefone", sem uso dele).</summary>
    public async Task<List<Coupon>> ListUsableAsync(Guid storeId, string phoneKey, CancellationToken ct = default)
    {
        var today = Billing.Today(clock.GetUtcNow());
        var valid = (await ListAsync(storeId, ct)).Where(c => Coupons.Problem(c, c.MinOrder, FulfillmentType.Delivery, today) is null).ToList();
        if (!valid.Any(c => c.OncePerPhone)) return valid;
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var used = await db.Orders.AsNoTracking()
            .Where(o => o.StoreId == storeId && o.PhoneKey == phoneKey && o.CouponCode != null && o.Status != OrderStatus.Canceled)
            .Select(o => o.CouponCode).Distinct().ToListAsync(ct);
        return valid.Where(c => !c.OncePerPhone || !used.Contains(c.Code)).ToList();
    }

    public async Task<Result<Coupon>> SaveAsync(Guid storeId, Coupon input, CancellationToken ct = default)
    {
        input.Code = Coupons.NormalizeCode(input.Code);
        if (input.Kind == CouponKind.FreeDelivery) input.Value = 0;
        if (Coupons.Validate(input) is { } error) return Result<Coupon>.Fail(error);

        await using var db = await dbFactory.CreateDbContextAsync(ct);
        if (await db.Coupons.AnyAsync(c => c.StoreId == storeId && c.Code == input.Code && c.Id != input.Id, ct))
            return Result<Coupon>.Fail("Já existe um cupom com este código.");

        var coupon = await db.Coupons.FirstOrDefaultAsync(c => c.Id == input.Id && c.StoreId == storeId, ct);
        if (coupon is null)
        {
            coupon = new Coupon { Id = input.Id, StoreId = storeId, CreatedAt = clock.GetUtcNow() };
            db.Coupons.Add(coupon);
        }
        coupon.Code = input.Code;
        coupon.Kind = input.Kind;
        coupon.Value = input.Value;
        coupon.MinOrder = input.MinOrder;
        coupon.ExpiresOn = input.ExpiresOn;
        coupon.MaxUses = input.MaxUses;
        coupon.OncePerPhone = input.OncePerPhone;
        coupon.IsActive = input.IsActive;
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException)
        {
            return Result<Coupon>.Fail("O cupom foi usado enquanto você editava. Tente de novo.");
        }
        return Result<Coupon>.Ok(coupon);
    }

    /// <summary>Exclui o cupom. Se já foi usado, só desativa (os pedidos guardam o código).</summary>
    public async Task DeleteAsync(Guid storeId, Guid couponId, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var coupon = await db.Coupons.FirstOrDefaultAsync(c => c.Id == couponId && c.StoreId == storeId, ct);
        if (coupon is null) return;
        if (coupon.Uses == 0) db.Coupons.Remove(coupon);
        else coupon.IsActive = false;
        await db.SaveChangesAsync(ct);
    }

    /// <summary>Confere o cupom no carrinho (o valor final é recalculado ao enviar o pedido).</summary>
    public async Task<Result<CouponCheck>> CheckAsync(Guid storeId, string? code, decimal subtotal, decimal deliveryFee,
        FulfillmentType fulfillment, string? phone, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        return await CouponRules.CheckAsync(db, storeId, code, subtotal, deliveryFee, fulfillment, phone, clock.GetUtcNow(), ct);
    }
}

internal static class CouponRules
{
    public static async Task<Result<CouponCheck>> CheckAsync(AppDbContext db, Guid storeId, string? code, decimal subtotal,
        decimal deliveryFee, FulfillmentType fulfillment, string? phone, DateTimeOffset now, CancellationToken ct)
    {
        var normalized = Coupons.NormalizeCode(code);
        var coupon = normalized.Length == 0 ? null
            : await db.Coupons.FirstOrDefaultAsync(c => c.StoreId == storeId && c.Code == normalized, ct);
        if (coupon is null) return Result<CouponCheck>.Fail("Cupom não encontrado. Confira o código.");
        if (Coupons.Problem(coupon, subtotal, fulfillment, Billing.Today(now)) is { } problem) return Result<CouponCheck>.Fail(problem);

        if (coupon.OncePerPhone)
        {
            var digits = Formatting.OnlyDigits(phone);
            if (digits.Length < 10) return Result<CouponCheck>.Fail("Informe seu telefone para usar este cupom.");
            var phones = await db.Orders.AsNoTracking()
                .Where(o => o.StoreId == storeId && o.CouponCode == coupon.Code && o.Status != OrderStatus.Canceled)
                .Select(o => o.CustomerPhone).ToListAsync(ct);
            if (phones.Any(p => SamePhone(p, digits))) return Result<CouponCheck>.Fail("Este cupom já foi usado neste telefone.");
        }

        return Result<CouponCheck>.Ok(new CouponCheck(coupon, Coupons.Discount(coupon, subtotal, deliveryFee)));
    }

    /// <summary>Mesmo telefone, com ou sem 55 e 0 na frente.</summary>
    private static bool SamePhone(string stored, string digits) => Local(stored) == Local(digits);

    private static string Local(string phone)
    {
        var d = Formatting.OnlyDigits(phone).TrimStart('0');
        return d.Length >= 12 && d.StartsWith("55") ? d[2..] : d;
    }
}
