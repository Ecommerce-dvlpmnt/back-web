using System.Globalization;
using EcommerceBackend.Application.DTOs.Orders;
using EcommerceBackend.Application.Exceptions;
using EcommerceBackend.Domain.Entities;
using EcommerceBackend.Domain.Enums;

namespace EcommerceBackend.Application.Services;

public sealed record PlannedOrderItem(
    Guid ProductId,
    string ProductNameSnapshot,
    string? ProductSku,
    int Quantity,
    decimal UnitPrice,
    decimal UnitDropPrice);

public sealed record OrderItemsPatchPlan(
    IReadOnlyList<PlannedOrderItem> Items,
    IReadOnlyDictionary<Guid, int> StockAdjustments,
    IReadOnlyList<string> ChangeNotes,
    bool ItemsModified);

public static class OrderPatchEngine
{
    private static readonly OrderStatus[] NonEditableItemStatuses =
    [
        OrderStatus.Delivered,
        OrderStatus.Cancelled,
        OrderStatus.Refused,
        OrderStatus.Returned
    ];

    public static bool CanModifyOrderItems(OrderStatus status) =>
        !NonEditableItemStatuses.Contains(status);

    public static OrderItemsPatchPlan PlanItemChanges(
        Order order,
        PatchOrderRequest request,
        IReadOnlyDictionary<Guid, Product> productsById,
        IReadOnlyDictionary<string, Product> productsBySkuUpper)
    {
        ArgumentNullException.ThrowIfNull(order);
        ArgumentNullException.ThrowIfNull(request);

        if (request.Items is not null && request.ItemOperations is not null)
        {
            throw new ArgumentException(
                "Не можна одночасно передавати 'items' та 'itemOperations'. Оберіть один режим редагування.",
                nameof(request));
        }

        var existingByProductId = order.Items
            .GroupBy(i => i.ProductId)
            .ToDictionary(
                g => g.Key,
                g =>
                {
                    var first = g.First();
                    var prod = productsById.GetValueOrDefault(g.Key);
                    return new PlannedOrderItem(
                        g.Key,
                        first.ProductNameSnapshot,
                        prod?.Sku,
                        g.Sum(x => x.Quantity),
                        first.UnitPrice,
                        first.UnitDropPrice);
                });

        if (request.Items is null && (request.ItemOperations is null || request.ItemOperations.Count == 0))
        {
            return new OrderItemsPatchPlan(
                existingByProductId.Values.ToList(),
                new Dictionary<Guid, int>(),
                Array.Empty<string>(),
                ItemsModified: false);
        }

        if (!CanModifyOrderItems(order.OrderStatus))
        {
            throw new InvalidOperationException(
                $"Не можна змінювати склад товарів у замовленні зі статусом '{order.OrderStatus}'. Спочатку переведіть замовлення в активний статус.");
        }

        var working = new Dictionary<Guid, PlannedOrderItem>(existingByProductId);

        if (request.Items is not null)
        {
            if (request.Items.Count == 0)
            {
                throw new ArgumentException(
                    "Список 'items' не може бути порожнім. Для повного скасування замовлення змініть його статус на Cancelled.",
                    nameof(request));
            }

            working.Clear();

            foreach (var dto in request.Items)
            {
                if (dto.Quantity <= 0)
                {
                    throw new ArgumentException("Кількість товару в 'items' повинна бути більшою за 0.", nameof(request));
                }

                var product = ResolveProduct(dto.ProductId, dto.Sku, productsById, productsBySkuUpper);
                var existedBefore = existingByProductId.TryGetValue(product.Id, out var prev);

                if (!existedBefore && !product.IsActive)
                {
                    throw new InvalidOperationException(
                        $"Товар '{product.Name}' ({product.Sku}) знято з продажу та недоступний для додавання.");
                }

                if (working.TryGetValue(product.Id, out var alreadyAdded))
                {
                    var mergedQty = checked(alreadyAdded.Quantity + dto.Quantity);
                    var mergedPrice = dto.CustomUnitPrice.HasValue
                        ? Math.Round(dto.CustomUnitPrice.Value, 2)
                        : alreadyAdded.UnitPrice;
                    working[product.Id] = alreadyAdded with { Quantity = mergedQty, UnitPrice = mergedPrice };
                }
                else
                {
                    var unitPrice = dto.CustomUnitPrice.HasValue
                        ? Math.Round(dto.CustomUnitPrice.Value, 2)
                        : (existedBefore ? prev!.UnitPrice : product.Price);
                    var unitDropPrice = existedBefore ? prev!.UnitDropPrice : product.DropPrice;
                    var snapshotName = existedBefore ? prev!.ProductNameSnapshot : product.Name;

                    working[product.Id] = new PlannedOrderItem(
                        product.Id,
                        snapshotName,
                        product.Sku,
                        dto.Quantity,
                        unitPrice,
                        unitDropPrice);
                }
            }
        }
        else if (request.ItemOperations is { Count: > 0 })
        {
            foreach (var op in request.ItemOperations)
            {
                var action = op.Action?.Trim().ToLowerInvariant();
                switch (action)
                {
                    case "replace":
                    {
                        var oldProdId = ResolveExistingOrKnownProductId(
                            op.OldProductId,
                            op.OldSku,
                            working,
                            productsById,
                            productsBySkuUpper);

                        if (!working.TryGetValue(oldProdId, out var oldLine))
                        {
                            var label = !string.IsNullOrWhiteSpace(op.OldSku) ? op.OldSku.Trim() : oldProdId.ToString();
                            throw new InvalidOperationException(
                                $"Позицію '{label}' для заміни не знайдено у замовленні.");
                        }

                        var newProduct = ResolveProduct(op.ProductId, op.Sku, productsById, productsBySkuUpper);
                        var targetQty = op.Quantity ?? oldLine.Quantity;
                        if (targetQty <= 0)
                        {
                            throw new ArgumentException("Кількість при заміні ('replace') повинна бути більшою за 0.", nameof(request));
                        }

                        working.Remove(oldProdId);

                        var existedOriginally = existingByProductId.TryGetValue(newProduct.Id, out var origNew);
                        if (!existedOriginally && !newProduct.IsActive)
                        {
                            throw new InvalidOperationException(
                                $"Товар '{newProduct.Name}' ({newProduct.Sku}) знято з продажу та недоступний для заміни.");
                        }

                        if (working.TryGetValue(newProduct.Id, out var existingTargetLine))
                        {
                            var newUnitPrice = op.CustomUnitPrice.HasValue
                                ? Math.Round(op.CustomUnitPrice.Value, 2)
                                : existingTargetLine.UnitPrice;
                            working[newProduct.Id] = existingTargetLine with
                            {
                                Quantity = checked(existingTargetLine.Quantity + targetQty),
                                UnitPrice = newUnitPrice
                            };
                        }
                        else
                        {
                            var newUnitPrice = op.CustomUnitPrice.HasValue
                                ? Math.Round(op.CustomUnitPrice.Value, 2)
                                : (existedOriginally ? origNew!.UnitPrice : newProduct.Price);
                            var newDropPrice = existedOriginally ? origNew!.UnitDropPrice : newProduct.DropPrice;

                            working[newProduct.Id] = new PlannedOrderItem(
                                newProduct.Id,
                                newProduct.Name,
                                newProduct.Sku,
                                targetQty,
                                newUnitPrice,
                                newDropPrice);
                        }
                        break;
                    }

                    case "add":
                    {
                        var qtyToAdd = op.Quantity ?? 1;
                        if (qtyToAdd <= 0)
                        {
                            throw new ArgumentException("Кількість для операції 'add' повинна бути більшою за 0.", nameof(request));
                        }

                        var product = ResolveProduct(op.ProductId, op.Sku, productsById, productsBySkuUpper);
                        var existedOriginally = existingByProductId.TryGetValue(product.Id, out var orig);

                        if (working.TryGetValue(product.Id, out var current))
                        {
                            var updatedPrice = op.CustomUnitPrice.HasValue
                                ? Math.Round(op.CustomUnitPrice.Value, 2)
                                : current.UnitPrice;
                            working[product.Id] = current with
                            {
                                Quantity = checked(current.Quantity + qtyToAdd),
                                UnitPrice = updatedPrice
                            };
                        }
                        else
                        {
                            if (!existedOriginally && !product.IsActive)
                            {
                                throw new InvalidOperationException(
                                    $"Товар '{product.Name}' ({product.Sku}) знято з продажу та недоступний для додавання.");
                            }

                            var unitPrice = op.CustomUnitPrice.HasValue
                                ? Math.Round(op.CustomUnitPrice.Value, 2)
                                : (existedOriginally ? orig!.UnitPrice : product.Price);
                            var dropPrice = existedOriginally ? orig!.UnitDropPrice : product.DropPrice;

                            working[product.Id] = new PlannedOrderItem(
                                product.Id,
                                product.Name,
                                product.Sku,
                                qtyToAdd,
                                unitPrice,
                                dropPrice);
                        }
                        break;
                    }

                    case "set":
                    {
                        if (!op.Quantity.HasValue || op.Quantity.Value < 0)
                        {
                            throw new ArgumentException("Для операції 'set' необхідно вказати невід'ємну кількість (0 = видалити).", nameof(request));
                        }

                        var targetQty = op.Quantity.Value;
                        if (targetQty == 0)
                        {
                            var remId = ResolveExistingOrKnownProductId(op.ProductId, op.Sku, working, productsById, productsBySkuUpper);
                            working.Remove(remId);
                            break;
                        }

                        var product = ResolveProduct(op.ProductId, op.Sku, productsById, productsBySkuUpper);
                        var existedOriginally = existingByProductId.TryGetValue(product.Id, out var orig);

                        if (working.TryGetValue(product.Id, out var current))
                        {
                            var updatedPrice = op.CustomUnitPrice.HasValue
                                ? Math.Round(op.CustomUnitPrice.Value, 2)
                                : current.UnitPrice;
                            working[product.Id] = current with
                            {
                                Quantity = targetQty,
                                UnitPrice = updatedPrice
                            };
                        }
                        else
                        {
                            if (!existedOriginally && !product.IsActive)
                            {
                                throw new InvalidOperationException(
                                    $"Товар '{product.Name}' ({product.Sku}) знято з продажу та недоступний для додавання.");
                            }

                            var unitPrice = op.CustomUnitPrice.HasValue
                                ? Math.Round(op.CustomUnitPrice.Value, 2)
                                : (existedOriginally ? orig!.UnitPrice : product.Price);
                            var dropPrice = existedOriginally ? orig!.UnitDropPrice : product.DropPrice;

                            working[product.Id] = new PlannedOrderItem(
                                product.Id,
                                product.Name,
                                product.Sku,
                                targetQty,
                                unitPrice,
                                dropPrice);
                        }
                        break;
                    }

                    case "remove":
                    {
                        var remId = ResolveExistingOrKnownProductId(op.ProductId, op.Sku, working, productsById, productsBySkuUpper);
                        if (!working.Remove(remId))
                        {
                            var label = !string.IsNullOrWhiteSpace(op.Sku) ? op.Sku.Trim() : remId.ToString();
                            throw new InvalidOperationException($"Позицію '{label}' не знайдено у замовленні.");
                        }
                        break;
                    }

                    default:
                        throw new ArgumentException(
                            $"Непідтримувана дія '{op.Action}'. Доступні дії: replace, add, set, remove.",
                            nameof(request));
                }
            }
        }

        if (working.Count == 0)
        {
            throw new InvalidOperationException(
                "У замовленні повинна залишитися хоча б одна позиція. Для повного скасування змініть статус замовлення на Cancelled.");
        }

        // Обчислення дельти складу (stockAdjustment: від'ємне = списати зі складу, додатне = повернути на склад)
        var allProductIds = existingByProductId.Keys.Union(working.Keys).Order().ToArray();
        var stockAdjustments = new Dictionary<Guid, int>();
        var shortages = new List<InsufficientStockItem>();
        var changeNotes = new List<string>();
        var anyModified = false;

        foreach (var pid in allProductIds)
        {
            var oldItem = existingByProductId.GetValueOrDefault(pid);
            var newItem = working.GetValueOrDefault(pid);
            var oldQty = oldItem?.Quantity ?? 0;
            var newQty = newItem?.Quantity ?? 0;
            var diffToDeduct = newQty - oldQty;

            if (diffToDeduct > 0)
            {
                if (!productsById.TryGetValue(pid, out var prod) || prod.Stock < diffToDeduct)
                {
                    var available = productsById.TryGetValue(pid, out var pAvail) ? pAvail.Stock : 0;
                    var name = newItem?.ProductNameSnapshot ?? oldItem?.ProductNameSnapshot ?? pid.ToString();
                    shortages.Add(new InsufficientStockItem(pid, name, diffToDeduct, available));
                }
                else
                {
                    stockAdjustments[pid] = -diffToDeduct;
                }
            }
            else if (diffToDeduct < 0)
            {
                stockAdjustments[pid] = -diffToDeduct; // +повернення на склад
            }

            if (oldQty == 0 && newQty > 0 && newItem is not null)
            {
                anyModified = true;
                changeNotes.Add($"+ {FormatItemTag(newItem)} ×{newQty}");
            }
            else if (oldQty > 0 && newQty == 0 && oldItem is not null)
            {
                anyModified = true;
                changeNotes.Add($"− {FormatItemTag(oldItem)} ×{oldQty}");
            }
            else if (oldItem is not null && newItem is not null)
            {
                if (oldQty != newQty)
                {
                    anyModified = true;
                    changeNotes.Add($"{FormatItemTag(newItem)}: {oldQty} → {newQty} шт.");
                }

                if (oldItem.UnitPrice != newItem.UnitPrice)
                {
                    anyModified = true;
                    changeNotes.Add(string.Format(
                        CultureInfo.InvariantCulture,
                        "{0}: ціна {1:0.00} → {2:0.00} грн",
                        FormatItemTag(newItem),
                        oldItem.UnitPrice,
                        newItem.UnitPrice));
                }
            }
        }

        if (shortages.Count > 0)
        {
            throw new InsufficientStockException(shortages);
        }

        return new OrderItemsPatchPlan(
            working.Values.OrderBy(i => i.ProductId).ToList(),
            stockAdjustments,
            changeNotes,
            anyModified);
    }

    private static string FormatItemTag(PlannedOrderItem item) =>
        !string.IsNullOrWhiteSpace(item.ProductSku)
            ? $"{item.ProductNameSnapshot} [{item.ProductSku}]"
            : item.ProductNameSnapshot;

    private static Product ResolveProduct(
        Guid? productId,
        string? sku,
        IReadOnlyDictionary<Guid, Product> productsById,
        IReadOnlyDictionary<string, Product> productsBySkuUpper)
    {
        if (productId.HasValue && productId.Value != Guid.Empty)
        {
            if (productsById.TryGetValue(productId.Value, out var byId))
                return byId;

            throw new KeyNotFoundException($"Товар з ID '{productId.Value}' не знайдено.");
        }

        if (!string.IsNullOrWhiteSpace(sku))
        {
            var normSku = sku.Trim().ToUpperInvariant();
            if (productsBySkuUpper.TryGetValue(normSku, out var bySku))
                return bySku;

            throw new KeyNotFoundException($"Товар з артикулом '{sku.Trim()}' не знайдено.");
        }

        throw new ArgumentException("Для позиції необхідно вказати 'productId' або 'sku'.");
    }

    private static Guid ResolveExistingOrKnownProductId(
        Guid? productId,
        string? sku,
        IReadOnlyDictionary<Guid, PlannedOrderItem> working,
        IReadOnlyDictionary<Guid, Product> productsById,
        IReadOnlyDictionary<string, Product> productsBySkuUpper)
    {
        if (productId.HasValue && productId.Value != Guid.Empty)
        {
            return productId.Value;
        }

        if (!string.IsNullOrWhiteSpace(sku))
        {
            var normSku = sku.Trim().ToUpperInvariant();
            if (productsBySkuUpper.TryGetValue(normSku, out var bySku))
                return bySku.Id;

            var inWorking = working.Values.FirstOrDefault(w =>
                !string.IsNullOrWhiteSpace(w.ProductSku) &&
                string.Equals(w.ProductSku.Trim(), normSku, StringComparison.OrdinalIgnoreCase));
            if (inWorking is not null)
                return inWorking.ProductId;

            throw new KeyNotFoundException($"Товар з артикулом '{sku.Trim()}' не знайдено.");
        }

        throw new ArgumentException("Необхідно вказати 'productId'/'oldProductId' або 'sku'/'oldSku'.");
    }
}
