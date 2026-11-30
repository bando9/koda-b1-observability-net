using KodaStore.Application.DTOs;
using KodaStore.Domain.Entities;
using KodaStore.Application.Repositories;
using Microsoft.Extensions.Logging;

namespace KodaStore.Application.Services;

public sealed class ProductService : IProductService
{
    private readonly IProductRepository _repository;
    private readonly ILogger<ProductService> _logger;
    public ProductService(IProductRepository repository, ILogger<ProductService> logger )
    {
        _repository = repository;
        _logger = logger;
    }

    // CREATE
    public async Task<ProductResponse?> CreateAsync(ProductRequest request, CancellationToken cancellationToken)
    {
        var product = new Product(request.ProductCode, request.Name, request.Price, request.Stock, request.CategoryId, request.Description);

        var created = await _repository.TryAddAsync(product, cancellationToken);

        return created ? ProductResponse.FromModel(product) : null;
    }

    // DELETE
    public Task<bool> DeleteAsync(string productCode, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(productCode
        ) || productCode.Trim().Length > 30)
        {
            return Task.FromResult(false);
        }
        return _repository.TryDeleteAsync(productCode, cancellationToken);
    }

    public async Task<IReadOnlyList<ProductResponse>> GetAllAsync(CancellationToken cancellationToken)
    {
        var products = await _repository.GetAllAsync(cancellationToken);

        return products.Select(ProductResponse.FromModel).ToArray();
    }

    public async Task<ProductResponse?> GetByCodeAsync(string productCode, CancellationToken cancellationToken)
    {
        _logger.LogDebug("productCode : {productCode}",productCode);
        if (string.IsNullOrWhiteSpace(productCode
        ) || productCode.Trim().Length > 30)
        {
            _logger.LogInformation("product wih productCode {productCode} not found.",productCode);
            return null;
        }
        var product = await _repository.GetByCodeAsync(productCode, cancellationToken);

        if(product is null)
        {
            _logger.LogInformation("product wih productCode {productCode} not found.",productCode);
            return null;
        }
        
        _logger.LogInformation("get product by {productCode} success.",productCode);
        
        return ProductResponse.FromModel(product);
    }

    // Update
    public async Task<ProductResponse?> UpdateAsync(string productCode, UpdateProductRequest request, CancellationToken cancellationToken)
    {
        _logger.LogDebug("productCode: {productCode}",productCode);
        var product = new Product(productCode, request.Name, request.Price, request.Stock, request.CategoryId,request.Description);

        var updated = await _repository.TryUpdateAsync(product, cancellationToken);

        _logger.LogDebug("product with productCode {productCode} success updated.",productCode);

        return updated ? ProductResponse.FromModel(product) : null;
    }
}