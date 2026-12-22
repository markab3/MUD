using System;
using System.Collections.Generic;
using System.Linq;
using MongoDB.Bson.Serialization.Attributes;
using MUD.Core.ItemTemplates;
using MUD.Core.Repositories.Interfaces;

namespace MUD.Core.GameObjects
{
    // One line of a shop's starting stock: an item template key and how many items to make from it (specs/SHOPS.md).
    public class ShopStockEntry
    {
        [BsonElement("template")]
        public string Template { get; set; }

        [BsonElement("count")]
        public int Count { get; set; }
    }

    // A room that is a shop (specs/SHOPS.md): a kind of room (specs/ROOM_FILES.md section 4a), stored with the class name ShopRoom. It holds a stock of items for
    // sale and implements IContainer for it (Contents is the stock; the capacity is unlimited). The stock is REAL items: buying removes an item, selling adds one.
    // It is kept apart from the items lying in the room (Room.Items). The two percents and the starting stock are definition; the stock is state.
    [BsonDiscriminator(Required = true)]
    public class ShopRoom : Room, IContainer
    {
        public const string KindName = "shop";
        public const int DefaultSellPercent = 100;
        public const int DefaultBuyPercent = 50;

        // The stored fields only a shop room owns. A room of another kind has none of them (a kind change drops them).
        public static readonly string[] OwnedFields = new[] { "sellPercent", "buyPercent", "startingStock", "stock", "stocked" };

        public ShopRoom(IRoomRepository roomRepository) : base(roomRepository) { }

        [BsonIgnore]
        public override string Kind { get { return KindName; } }

        // The items in stock, in the order they came; always stored (an empty stock stored as empty is what keeps the starting stock from being made again).
        [BsonElement("stock")]
        public List<InventoryItem> Contents { get { return _contents ?? (_contents = new List<InventoryItem>()); } set { _contents = value; } }

        private List<InventoryItem> _contents;

        // True once a stock has been stored for this shop, even an empty one. A stored shop document without the element has not been stocked yet.
        [BsonElement("stocked")]
        public bool Stocked { get; set; }

        // A shop holds without limit.
        [BsonIgnore]
        public int Capacity { get { return int.MaxValue; } set { } }

        // What a player pays, as a percent of the item's value.
        [BsonElement("sellPercent")]
        [BsonDefaultValue(DefaultSellPercent)]
        public int SellPercent { get; set; } = DefaultSellPercent;

        // What the shop pays a player, as a percent of the item's value.
        [BsonElement("buyPercent")]
        [BsonDefaultValue(DefaultBuyPercent)]
        public int BuyPercent { get; set; } = DefaultBuyPercent;

        // The item templates (key and count) the stock is made from when the shop is first stocked.
        [BsonElement("startingStock")]
        public List<ShopStockEntry> StartingStock { get { return _startingStock ?? (_startingStock = new List<ShopStockEntry>()); } set { _startingStock = value; } }

        private List<ShopStockEntry> _startingStock;

        public bool ShouldSerializeStartingStock() { return StartingStock.Count > 0; }

        // What a player pays for the item: its value times the sell percent, rounded to the nearest whole gold (halves up).
        public int PriceOf(InventoryItem item) { return Percent(item.Value, SellPercent); }

        // What the shop pays for the item: its value times the buy percent, rounded to the nearest whole gold (halves up).
        public int PaymentFor(InventoryItem item) { return Percent(item.Value, BuyPercent); }

        private static int Percent(int value, int percent) { return (int)(((long)value * percent + 50) / 100); }

        // Takes the definition (percents, starting stock) of another copy of this shop; its own stock stays unless it was never stocked and the other was.
        public ShopRoom TakeDefinition(ShopRoom source)
        {
            SellPercent = source.SellPercent;
            BuyPercent = source.BuyPercent;
            StartingStock = source.StartingStock;
            if (!Stocked && source.Stocked) { Contents = source.Contents; Stocked = true; }
            return this;
        }

        // The definition of a room, and the shop part of it when the other is a shop too.
        public override void ApplyDefinition(Room source)
        {
            base.ApplyDefinition(source);
            if (source is ShopRoom shop) { TakeDefinition(shop); }
        }

        // The stock is state: it is written with the items of the room.
        protected override void AddStateFields(MongoDB.Bson.BsonDocument state, MongoDB.Bson.BsonDocument whole)
        {
            state["stock"] = whole["stock"];
            state["stocked"] = whole["stocked"];
        }

        // Makes the stock from the starting stock when the shop has never been stocked; does nothing otherwise. A template that does not exist is skipped.
        // Returns true when it stocked the shop now.
        public bool StockFrom(Func<string, ItemTemplate> find)
        {
            if (Stocked) { return false; }
            foreach (ShopStockEntry entry in StartingStock)
            {
                ItemTemplate template = find(entry.Template);
                // A template that does not exist is skipped, and a shop does not stock coins.
                if (template == null || template.Kind == Coins.KindName) { continue; }
                for (int i = 0; i < entry.Count; i++) { Contents.Add(template.ToItem()); }
            }
            Stocked = true;
            return true;
        }
    }
}
