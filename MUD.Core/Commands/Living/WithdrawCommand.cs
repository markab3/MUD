using MUD.Core.GameObjects;

namespace MUD.Core.Commands
{
    // withdraw <amount> | withdraw all (specs/BANKS.md): the balance of the withdrawer here shrinks and the same number of coins move from the vault of the bank this
    // room is into the purse.
    public class WithdrawCommand : ICommand
    {
        public string[] CommandKeywords { get => new string[] { "withdraw" }; }

        public CommandCategories CommandCategory { get => CommandCategories.Default; }
        public string SourceFile { get => MUD.Contracts.SourcePaths.Capture(); }

        public string HelpText { get => "Take coins from your balance at the bank you are in into your purse. Balances are local to each bank. See balance and deposit.\r\n \r\nSyntax: withdraw <amount>\r\n        withdraw all"; }

        public object[] ParseCommand(Living commandIssuer, string input)
        {
            return new object[] { this.StripKeyword(input) };
        }

        public void DoCommand(Living commandIssuer, object[] commandArgs)
        {
            Room room = commandIssuer.CurrentLocation;
            if (!(room is BankRoom bank)) { commandIssuer.ReceiveMessage("There is no bank here."); return; }
            string requested = ((string)commandArgs[0] ?? string.Empty).Trim();
            if (requested.Length == 0) { commandIssuer.ReceiveMessage("Withdraw how much? Syntax: withdraw <amount> or withdraw all"); return; }

            int balance = bank.BalanceOf(commandIssuer.Id);
            int amount;
            if (requested.ToLowerInvariant() == "all")
            {
                amount = balance;
                if (amount == 0) { commandIssuer.ReceiveMessage("You have no balance here."); return; }
            }
            else if (!int.TryParse(requested, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out amount) || amount < 1)
            {
                commandIssuer.ReceiveMessage("That is not an amount of gold. Syntax: withdraw <amount> or withdraw all");
                return;
            }
            if (amount > balance)
            {
                commandIssuer.ReceiveMessage(string.Format("You can't withdraw {0} gold: your balance here is {1} gold.", amount, balance));
                return;
            }
            // The coins join the purse and their weight counts against the carry rule.
            if ((long)commandIssuer.CarriedWeight + (long)amount * Coins.CoinWeight > Living.MaxCarriedWeight)
            {
                commandIssuer.ReceiveMessage("You can't carry that much: it is too heavy.");
                return;
            }
            if (!bank.TakeFromVault(amount))
            {
                commandIssuer.ReceiveMessage("The vault does not hold that much.");
                return;
            }

            commandIssuer.Purse.Add(amount);
            if (balance == amount) { bank.Balances.Remove(commandIssuer.Id); } else { bank.Balances[commandIssuer.Id] = balance - amount; }
            // Write-through. Player first, then room: a crash between the two duplicates the coins rather than losing them.
            (commandIssuer as Player)?.Save(true);
            room.SaveState();
            commandIssuer.ReceiveMessage(string.Format("You withdraw {0}. Your balance here is {1} gold.", Coins.Text(amount), balance - amount));
            room.TellRoom(string.Format("{0} makes a withdrawal.", commandIssuer.DisplayName), new Living[] { commandIssuer });
        }
    }
}
