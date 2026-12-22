using System.Collections.Generic;
using System.Linq;
using MongoDB.Bson;
using MUD.Contracts;
using MUD.Core.GameObjects;

namespace MUD.Core.Administration
{
    // The shop part of a room edit (specs/SHOPS.md): checking what was sent, the stored definition for the audit, and the detail sent back.
    public sealed partial class AdminApi
    {
        public const int MaxShopPercent = 10000;
        public const int MaxShopStockLines = 50;
        public const int MaxShopStockCount = 1000;

        // The shop room carrying the definition the caller sent (percents and starting stock, nothing stocked), or null when none was sent. Every broken rule adds a field error on "Shop".
        private ShopRoom CheckShop(RoomShop sent, List<FieldError> errors)
        {
            if (sent == null) { return null; }
            if (sent.SellPercent < 0 || sent.SellPercent > MaxShopPercent) { errors.Add(AdminPlayerValidator.Error("Shop", "The sell percent must be a whole number from 0 to " + MaxShopPercent + ".")); }
            if (sent.BuyPercent < 0 || sent.BuyPercent > MaxShopPercent) { errors.Add(AdminPlayerValidator.Error("Shop", "The buy percent must be a whole number from 0 to " + MaxShopPercent + ".")); }
            if (sent.StartingStock.Count > MaxShopStockLines) { errors.Add(AdminPlayerValidator.Error("Shop", "A shop may have at most " + MaxShopStockLines + " stock lines.")); }
            var shop = new ShopRoom(_rooms) { SellPercent = sent.SellPercent, BuyPercent = sent.BuyPercent };
            foreach (ShopStockLine line in sent.StartingStock)
            {
                string template = (line.Template ?? string.Empty).Trim();
                if (line.Count < 1 || line.Count > MaxShopStockCount) { errors.Add(AdminPlayerValidator.Error("Shop", "Each stock count must be a whole number from 1 to " + MaxShopStockCount + ".")); }
                else if (template.Length == 0 || (_itemTemplates != null && _itemTemplates.Get(template) == null)) { errors.Add(AdminPlayerValidator.Error("Shop", "Each stock line must name an item template that exists.")); }
                else if (_itemTemplates != null && _itemTemplates.Get(template).Kind == Coins.KindName) { errors.Add(AdminPlayerValidator.Error("Shop", "A shop does not stock coins.")); }
                else { shop.StartingStock.Add(new ShopStockEntry { Template = template, Count = line.Count }); }
            }
            return shop;
        }

        // The wanted shop with the live room's stock: a shop that was stocked keeps its items, one that was not is stocked from its starting stock now.
        private ShopRoom ShopWithStock(ShopRoom wanted, ShopRoom current)
        {
            if (current != null) { wanted.Contents = current.Contents; wanted.Stocked = current.Stocked; }
            wanted.StockFrom(key => _itemTemplates == null ? null : _itemTemplates.Get(key));
            return wanted;
        }

        // The kind word of a stored room document: its class name is the last entry of "_t"; a document with no discriminator is a plain room.
        private static string KindOf(BsonDocument room)
        {
            BsonValue names = room.GetValue("_t", BsonNull.Value);
            BsonValue last = names.IsBsonArray && names.AsBsonArray.Count > 0 ? names.AsBsonArray[names.AsBsonArray.Count - 1] : names;
            return Room.KindOfClass(last.IsString ? last.AsString : null) ?? Room.PlainKindName;
        }

        // The definition of a shop as audited: percents and starting stock (the stock itself is state). Null for no shop.
        private static BsonValue ShopDefinition(ShopRoom shop)
        {
            if (shop == null) { return BsonNull.Value; }
            return new BsonDocument
            {
                { "sellPercent", shop.SellPercent }, { "buyPercent", shop.BuyPercent },
                { "startingStock", new BsonArray(shop.StartingStock.Select(e => (BsonValue)new BsonDocument { { "template", e.Template }, { "count", e.Count } })) },
            };
        }

        private static RoomShop ShopToDetail(ShopRoom shop)
        {
            var detail = new RoomShop { SellPercent = shop.SellPercent, BuyPercent = shop.BuyPercent, ItemsInStock = shop.Contents.Count };
            foreach (ShopStockEntry entry in shop.StartingStock) { detail.StartingStock.Add(new ShopStockLine { Template = entry.Template ?? string.Empty, Count = entry.Count }); }
            return detail;
        }

        // The shop of a stored room document, or null when the room is not a shop.
        private static RoomShop ShopToDetail(BsonDocument shop)
        {
            if (KindOf(shop) != ShopRoom.KindName) { return null; }
            var detail = new RoomShop
            {
                SellPercent = Number(shop, "sellPercent") ?? ShopRoom.DefaultSellPercent,
                BuyPercent = Number(shop, "buyPercent") ?? ShopRoom.DefaultBuyPercent,
                ItemsInStock = shop.TryGetValue("stock", out BsonValue stock) && stock.IsBsonArray ? stock.AsBsonArray.Count : 0,
            };
            if (shop.TryGetValue("startingStock", out BsonValue lines) && lines.IsBsonArray)
            {
                foreach (BsonValue line in lines.AsBsonArray.Where(l => l.IsBsonDocument))
                {
                    detail.StartingStock.Add(new ShopStockLine { Template = Text(line.AsBsonDocument, "template") ?? string.Empty, Count = Number(line.AsBsonDocument, "count") ?? 0 });
                }
            }
            return detail;
        }
    }
}
