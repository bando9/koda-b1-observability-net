
using KodaStore.Infrastructure.Persistence;
using KodaStore.Domain.Entities;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using KodaStore.Application.Repositories;
using Microsoft.Extensions.Logging;


namespace KodaStore.Infrastructure.Repositories;


public sealed class EfProductRepository : IProductRepository
{

    private readonly AppDbContext _db;
    private readonly ILogger<EfProductRepository> _logger;

    public EfProductRepository(AppDbContext db,ILogger<EfProductRepository> logger){
        _db=db;
        _logger=logger;
    }
    public async Task<IReadOnlyList<Product>> GetAllAsync(CancellationToken cancellationToken)
    {
        _logger.LogDebug("Success get all products");
        return await _db.Products.AsNoTracking().Include(p=>p.CategoryEntity).OrderBy(p => p.ProductCode).ToListAsync(cancellationToken);
    }

    public async Task<Product?> GetByCodeAsync(string productCode, CancellationToken cancellationToken)
    {
        _logger.LogDebug("productCode: {productCode}",productCode);
        return await _db.Products.AsNoTracking().Include(p=>p.CategoryEntity).FirstOrDefaultAsync(p => p.ProductCode == productCode, cancellationToken);
    }

    public async Task<bool> TryAddAsync(Product product, CancellationToken cancellationToken)
    {
        _db.Products.Add(product);        

        try
        {
            await _db.SaveChangesAsync(cancellationToken);
            return true;
        }
        catch (DbUpdateException e) when (e.InnerException is SqlException {Number: 2601 or 2627})
        {
            
            return false;
        }
    }

    public async Task<bool> TryDeleteAsync(string productCode, CancellationToken cancellationToken)
    {
        var code = productCode.Trim().ToUpperInvariant();
        var existing = await _db.Products.FirstOrDefaultAsync(p => p.ProductCode == productCode, cancellationToken);

        if (existing is null)
        {
            return false;
        }

        _db.Products.Remove(existing);

        await _db.SaveChangesAsync(cancellationToken);

        return true;
    }

    public async Task<bool> TryUpdateAsync(Product product, CancellationToken cancellationToken)
    {
        _logger.LogDebug("productCode: {productCode}", product.ProductCode);

        var existing = await _db.Products.FirstOrDefaultAsync(p => p.ProductCode == product.ProductCode, cancellationToken);

        if(existing is null)
        {
        _logger.LogInformation("product with productCode {productCode} not found", product.ProductCode);
            return false;
        }

        existing.UpdateDetail(
            product.Name,
            product.Price,
            product.Stock, 
            product.CategoryId,
            product.Description
        );

        await _db.SaveChangesAsync(cancellationToken);

        _logger.LogInformation("product with productCode {productCode} updated.", product.ProductCode);

        return true;

    }
}