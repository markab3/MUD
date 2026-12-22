namespace MUD.Core.GameObjects
{
    // The answer of IContainer.Add: the item went in, or the one reason it did not.
    public enum ContainerAddResult
    {
        Added,
        // The contents would weigh more than the capacity.
        TooHeavy,
        // The item is the container itself.
        InsideItself,
        // The item is a container that holds this one (at any depth).
        InsideWhatItHolds,
        // The container is a purse and the item is not coins.
        NotCoins,
    }
}
