using MUD.Core.GameObjects;

namespace MUD.Core.Commands
{
    // deposit <amount> | deposit all (specs/BANKS.md): moves coins from the purse into the vault of the bank this room is, and the balance of the depositor here grows
    // by the same amount. Only the purse is used; coins in other containers are not touched.
    public class DepositCommand : ICommand
    {
        public string[] CommandKeywords { get => new string[] { "deposit" }; }

        public CommandCategories CommandCategory { get => CommandCategories.Default; }
        public string SourceFile { get => MUD.Contracts.SourcePaths.Capture(); }

        public string HelpText { get => "Put coins from your purse into the bank you are in. Your balance grows by the same amount. Balances are local to each bank. See balance and withdraw.\r\n \r\nSyntax: deposit <amount>\r\n        deposit all"; }

        public object[] ParseCommand(Living commandIssuer, string input)
        {
            return new object[] { this.StripKeyword(input) };
        }

        public void DoCommand(Living commandIssuer, object[] commandArgs)
        {
            Room room = commandIssuer.CurrentLocation;
            if (!(room is BankRoom bank)) { commandIssuer.ReceiveMessage("There is no bank here."); return; }
            string requested = ((string)commandArgs[0] ?? string.Empty).Trim();
            if (requested.Length == 0) { commandIssuer.ReceiveMessage("Deposit how much? Syntax: deposit <amount> or deposit all"); return; }

            int amount;
            if (requested.ToLowerInvariant() == "all")
            {
                amount = commandIssuer.Purse.Total;
                if (amount == 0) { commandIssuer.ReceiveMessage("You have no coins in your purse to deposit."); return; }
            }
            else if (!int.TryParse(requested, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out amount) || amount < 1)
            {
                commandIssuer.ReceiveMessage("That is not an amount of gold. Syntax: deposit <amount> or deposit all");
                return;
            }
            if (amount > commandIssuer.Purse.Total)
            {
                commandIssuer.ReceiveMessage(string.Format("You can't deposit {0}: you have only {1} in your purse.", Coins.Text(amount), Coins.Text(commandIssuer.Purse.Total)));
                return;
            }

            commandIssuer.Purse.Take(amount);
            bank.AddToVault(amount);
            int balance = bank.BalanceOf(commandIssuer.Id) + amount;
            bank.Balances[commandIssuer.Id] = balance;
            // Write-through. Room first, then player: a crash between the two duplicates the coins rather than losing them.
            room.SaveState();
            (commandIssuer as Player)?.Save(true);
            commandIssuer.ReceiveMessage(string.Format("You deposit {0}. Your balance here is {1} gold.", Coins.Text(amount), balance));
            room.TellRoom(string.Format("{0} makes a deposit.", commandIssuer.DisplayName), new Living[] { commandIssuer });
        }
    }
}
