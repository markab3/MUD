using MUD.Core.GameObjects;

namespace MUD.Core.Commands
{
    // balance, or check balance (specs/BANKS.md): the gold the issuer has in the bank this room is.
    public class BalanceCommand : ICommand
    {
        public string[] CommandKeywords { get => new string[] { "balance", "check balance" }; }

        public CommandCategories CommandCategory { get => CommandCategories.Default; }
        public string SourceFile { get => MUD.Contracts.SourcePaths.Capture(); }

        public string HelpText { get => "See how much gold you have in the bank you are in. Balances are local to each bank. See deposit and withdraw.\r\n \r\nSyntax: balance\r\n        check balance"; }

        public object[] ParseCommand(Living commandIssuer, string input)
        {
            return null;
        }

        public void DoCommand(Living commandIssuer, object[] commandArgs)
        {
            if (!(commandIssuer.CurrentLocation is BankRoom bank)) { commandIssuer.ReceiveMessage("There is no bank here."); return; }
            int balance = bank.BalanceOf(commandIssuer.Id);
            commandIssuer.ReceiveMessage(balance == 0 ? "You have no balance here." : string.Format("Your balance here is {0} gold.", balance));
        }
    }
}
