using Microsoft.EntityFrameworkCore;
using MenuD.Domain;
using MenuD.Infrastructure.Data;

namespace MenuD.Infrastructure.Services;

/// <summary>Gestão do cardápio pelo lojista. Toda operação é filtrada por storeId.</summary>
public class CatalogService(IDbContextFactory<AppDbContext> dbFactory)
{
    public async Task<List<Category>> GetCategoriesWithProductsAsync(Guid storeId, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var categories = await db.Categories.AsNoTracking()
            .Where(c => c.StoreId == storeId)
            .OrderBy(c => c.SortOrder).ThenBy(c => c.Name)
            .ToListAsync(ct);
        var products = await db.Products.AsNoTracking()
            .Where(p => p.StoreId == storeId)
            .Include(p => p.Sizes)
            .OrderBy(p => p.SortOrder).ThenBy(p => p.Name)
            .ToListAsync(ct);
        foreach (var c in categories)
            c.Products = products.Where(p => p.CategoryId == c.Id).ToList();
        return categories;
    }

    public async Task<Result<Category>> SaveCategoryAsync(Guid storeId, Category input, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(input.Name)) return Result<Category>.Fail("Informe o nome da categoria.");

        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var category = await db.Categories.FirstOrDefaultAsync(c => c.Id == input.Id && c.StoreId == storeId, ct);
        if (category is null)
        {
            var nextOrder = await db.Categories.Where(c => c.StoreId == storeId)
                .Select(c => (int?)c.SortOrder).MaxAsync(ct) ?? -1;
            category = new Category { Id = input.Id, StoreId = storeId, SortOrder = nextOrder + 1 };
            db.Categories.Add(category);
        }
        category.Name = input.Name.Trim();
        category.IsActive = input.IsActive;
        category.AllowsHalf = input.AllowsHalf;
        category.HalfPricing = Enum.IsDefined(input.HalfPricing) ? input.HalfPricing : HalfPricing.Highest;
        await db.SaveChangesAsync(ct);
        return Result<Category>.Ok(category);
    }

    public async Task<Result<bool>> DeleteCategoryAsync(Guid storeId, Guid categoryId, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        if (await db.Products.AnyAsync(p => p.CategoryId == categoryId && p.StoreId == storeId, ct))
            return Result<bool>.Fail("Remova ou mova os produtos desta categoria antes de excluí-la.");
        var category = await db.Categories.FirstOrDefaultAsync(c => c.Id == categoryId && c.StoreId == storeId, ct);
        if (category is not null)
        {
            db.Categories.Remove(category);
            await db.SaveChangesAsync(ct);
        }
        return Result<bool>.Ok(true);
    }

    /// <summary>Move a categoria uma posição para cima (-1) ou para baixo (+1).</summary>
    public async Task MoveCategoryAsync(Guid storeId, Guid categoryId, int direction, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var list = await db.Categories.Where(c => c.StoreId == storeId)
            .OrderBy(c => c.SortOrder).ThenBy(c => c.Name).ToListAsync(ct);
        var index = list.FindIndex(c => c.Id == categoryId);
        var target = index + Math.Sign(direction);
        if (index < 0 || target < 0 || target >= list.Count) return;
        (list[index], list[target]) = (list[target], list[index]);
        for (var i = 0; i < list.Count; i++) list[i].SortOrder = i;
        await db.SaveChangesAsync(ct);
    }

    public async Task<Product?> GetProductAsync(Guid storeId, Guid productId, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        return await db.Products.AsNoTracking()
            .Include(p => p.Addons.OrderBy(a => a.Name))
            .Include(p => p.Ingredients.OrderBy(i => i.Name))
            .Include(p => p.Sizes.OrderBy(s => s.SortOrder))
            .AsSplitQuery()
            .FirstOrDefaultAsync(p => p.Id == productId && p.StoreId == storeId, ct);
    }

    public async Task<Result<Product>> SaveProductAsync(Guid storeId, Product input, CancellationToken ct = default)
    {
        var errors = new List<string>();
        if (string.IsNullOrWhiteSpace(input.Name)) errors.Add("Informe o nome do produto.");
        if (input.Price < 0) errors.Add("O preço não pode ser negativo.");
        if (input.StockQuantity < 0) errors.Add("O estoque não pode ser negativo.");
        if (input.Addons.Any(a => string.IsNullOrWhiteSpace(a.Name) || a.Price < 0 || a.MaxQuantity < 1))
            errors.Add("Cada adicional precisa de nome, preço ≥ 0 e quantidade máxima ≥ 1.");
        if (input.Ingredients.Any(i => string.IsNullOrWhiteSpace(i.Name)))
            errors.Add("Ingredientes removíveis precisam de nome.");
        if (input.Sizes.Any(s => string.IsNullOrWhiteSpace(s.Name) || s.Price < 0))
            errors.Add("Cada tamanho precisa de nome e preço.");
        else if (input.Sizes.GroupBy(s => s.Name.Trim().ToLowerInvariant()).Any(g => g.Count() > 1))
            errors.Add("Há tamanhos com o mesmo nome.");

        await using var db = await dbFactory.CreateDbContextAsync(ct);
        if (!await db.Categories.AnyAsync(c => c.Id == input.CategoryId && c.StoreId == storeId, ct))
            errors.Add("Selecione uma categoria válida.");
        if (errors.Count > 0) return Result<Product>.Fail(errors);

        var product = await db.Products
            .Include(p => p.Addons).Include(p => p.Ingredients).Include(p => p.Sizes)
            .FirstOrDefaultAsync(p => p.Id == input.Id && p.StoreId == storeId, ct);
        // Só trava ao colocar mais um no ar: quem já passou do limite (mudou de plano) ainda edita o que tem.
        if (input.IsActive && product is not { IsActive: true } && await ProductLimitErrorAsync(db, storeId, ct) is { } limitError)
            return Result<Product>.Fail(limitError);
        if (product is null)
        {
            product = new Product { Id = input.Id, StoreId = storeId };
            db.Products.Add(product);
        }

        product.CategoryId = input.CategoryId;
        product.Name = input.Name.Trim();
        product.Description = input.Description?.Trim();
        product.Price = input.Price;
        product.ImagePath = input.ImagePath;
        product.StockQuantity = input.StockQuantity;
        product.IsActive = input.IsActive;
        product.SortOrder = input.SortOrder;

        EfSync.SyncChildren(db, product.Addons, input.Addons, a => a.Id, (target, source) =>
        {
            target.Name = source.Name.Trim();
            target.Price = source.Price;
            target.MaxQuantity = source.MaxQuantity;
            target.IsActive = source.IsActive;
        }, source => new ProductAddon { Id = source.Id, ProductId = product.Id });

        EfSync.SyncChildren(db, product.Ingredients, input.Ingredients, i => i.Id,
            (target, source) => target.Name = source.Name.Trim(),
            source => new ProductIngredient { Id = source.Id, ProductId = product.Id });

        // Com tamanhos, o preço "base" vira o menor deles (aparece como "a partir de").
        for (var i = 0; i < input.Sizes.Count; i++) input.Sizes[i].SortOrder = i;
        EfSync.SyncChildren(db, product.Sizes, input.Sizes, s => s.Id, (target, source) =>
        {
            target.Name = source.Name.Trim();
            target.Price = source.Price;
            target.SortOrder = source.SortOrder;
        }, source => new ProductSize { Id = source.Id, ProductId = product.Id });
        if (input.Sizes.Count > 0) product.Price = input.Sizes.Min(s => s.Price);

        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            return Result<Product>.Fail("O estoque foi alterado por um pedido enquanto você editava. Recarregue e tente novamente.");
        }
        return Result<Product>.Ok(product);
    }

    public async Task SetStockAsync(Guid storeId, Guid productId, int? stock, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var product = await db.Products.FirstOrDefaultAsync(p => p.Id == productId && p.StoreId == storeId, ct);
        if (product is null) return;
        product.StockQuantity = stock is < 0 ? 0 : stock;
        await db.SaveChangesAsync(ct);
    }

    public async Task<Result<bool>> SetProductActiveAsync(Guid storeId, Guid productId, bool active, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var product = await db.Products.FirstOrDefaultAsync(p => p.Id == productId && p.StoreId == storeId, ct);
        if (product is null) return Result<bool>.Fail("Produto não encontrado.");
        if (active && !product.IsActive && await ProductLimitErrorAsync(db, storeId, ct) is { } limitError)
            return Result<bool>.Fail(limitError);
        product.IsActive = active;
        await db.SaveChangesAsync(ct);
        return Result<bool>.Ok(true);
    }

    /// <summary>Produtos visíveis: é o que conta para o limite do plano.</summary>
    public async Task<int> CountVisibleProductsAsync(Guid storeId, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        return await db.Products.CountAsync(p => p.StoreId == storeId && p.IsActive, ct);
    }

    /// <summary>Mensagem de erro se o plano da loja não comporta mais um produto visível.</summary>
    private static async Task<string?> ProductLimitErrorAsync(AppDbContext db, Guid storeId, CancellationToken ct)
    {
        var plan = Plans.Get(await db.Stores.Where(s => s.Id == storeId).Select(s => s.Plan).FirstAsync(ct));
        if (plan.MaxProducts is not { } max) return null;
        if (await db.Products.CountAsync(p => p.StoreId == storeId && p.IsActive, ct) < max) return null;
        return $"O plano {plan.Name} permite até {max} produtos visíveis. Oculte um produto ou mude de plano.";
    }

    public async Task<string?> DeleteProductAsync(Guid storeId, Guid productId, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var product = await db.Products.FirstOrDefaultAsync(p => p.Id == productId && p.StoreId == storeId, ct);
        if (product is null) return null;
        db.Products.Remove(product);
        await db.SaveChangesAsync(ct);
        return product.ImagePath;
    }

}
