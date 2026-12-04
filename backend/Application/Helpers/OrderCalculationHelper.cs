using Application.Dtos.OrderItemIngredients;
using Application.Dtos.OrderItems;
using Domain;
using Infrastructure.Database;
using Microsoft.EntityFrameworkCore;

namespace Application.Helpers;

public static class OrderCalculationHelper
{
    public static async Task<List<OrderItem>> PopulateOrderItemsAsync(
        RestaurantOrderingContext context,
        IEnumerable<OrderItemCreateDto> itemDtos,
        Guid orderId
    )
    {
        var dtos = itemDtos.ToList();
        var menuItemIds = dtos.Select(dto => dto.MenuItemId).Distinct().ToList();

        var menuItems = await context
            .MenuItems.Where(mi => menuItemIds.Contains(mi.Id) && !mi.IsDeleted && mi.IsUsed)
            .Include(mi => mi.MenuItemIngredientRels)
            .ThenInclude(rel => rel.Ingredient)
            .ToDictionaryAsync(mi => mi.Id);

        var ingredients = await LoadExtraIngredientsAsync(
            context,
            dtos.SelectMany(dto => dto.ExtraIngredients)
        );

        var orderItems = new List<OrderItem>();

        foreach (var dto in dtos)
        {
            if (!menuItems.TryGetValue(dto.MenuItemId, out var menuItem))
                throw new BusinessRuleException(
                    $"MenuItem with ID {dto.MenuItemId} not found or no longer available."
                );

            var orderItem = new OrderItem
            {
                Id = Guid.NewGuid(),
                OrderId = orderId,
                Discount = dto.Discount ?? 0,
                MenuItemId = dto.MenuItemId,
                SpecialInstructions = dto.SpecialInstructions,
                Price = menuItem.Price,
            };

            ApplyIngredientChanges(
                orderItem,
                menuItem,
                dto.ExtraIngredients,
                dto.RemovedIngredientIds,
                ingredients
            );

            orderItems.Add(orderItem);
        }

        return orderItems;
    }

    /// <summary>Loads the ingredients requested as extras, keyed by id.</summary>
    public static Task<Dictionary<Guid, Ingredient>> LoadExtraIngredientsAsync(
        RestaurantOrderingContext context,
        IEnumerable<OrderItemIngredientAddDto> extras
    )
    {
        var ids = extras.Select(e => e.IngredientId).Distinct().ToList();

        return context.Ingredients.Where(i => ids.Contains(i.Id)).ToDictionaryAsync(i => i.Id);
    }

    /// <summary>
    /// Resets the item to the menu price and applies extra and removed ingredients.
    /// Used both when an item is created and when it is edited, so the price rules are the same.
    /// </summary>
    public static void ApplyIngredientChanges(
        OrderItem orderItem,
        MenuItem menuItem,
        IEnumerable<OrderItemIngredientAddDto> extras,
        IEnumerable<Guid> removedIngredientIds,
        IReadOnlyDictionary<Guid, Ingredient> ingredients
    )
    {
        orderItem.Price = menuItem.Price;
        orderItem.ExtraIngredients.Clear();
        orderItem.RemovedIngredients.Clear();

        foreach (var extra in extras)
        {
            if (
                !ingredients.TryGetValue(extra.IngredientId, out var ingredient)
                || ingredient.IsDeleted
                || !ingredient.CanBeUsedAsExtra
            )
                throw new BusinessRuleException(
                    $"Ingredient {extra.IngredientId} cannot be added as an extra."
                );

            if (extra.Quantity < 1)
                throw new BusinessRuleException("Extra ingredient quantity must be at least 1.");

            orderItem.Price += ingredient.Price * extra.Quantity;
            orderItem.ExtraIngredients.Add(
                new OrderItemIngredient
                {
                    Id = Guid.NewGuid(),
                    Name = ingredient.Name,
                    Price = ingredient.Price,
                    Quantity = extra.Quantity,
                }
            );
        }

        var menuIngredients = menuItem.MenuItemIngredientRels.ToDictionary(
            rel => rel.IngredientId,
            rel => rel.Ingredient
        );

        foreach (var removedId in removedIngredientIds.Distinct())
        {
            if (!menuIngredients.TryGetValue(removedId, out var ingredient))
                throw new BusinessRuleException(
                    $"Ingredient {removedId} cannot be removed because it's not part of the MenuItem."
                );

            orderItem.RemovedIngredients.Add(
                new OrderItemIngredient
                {
                    Id = Guid.NewGuid(),
                    Name = ingredient.Name,
                    Price = 0,
                    Quantity = 1,
                }
            );
        }
    }
}
