using System.Linq;
using MUD.Core.GameObjects;
using MUD.CoreApi;

namespace MUD.Core.Commands
{
    public class TellCommand : ICommand
    {

        public string[] CommandKeywords { get => new string[] { "tell", "t" }; }

        public CommandCategories CommandCategory { get => CommandCategories.Default; }
        public string SourceFile { get => MUD.Contracts.SourcePaths.Capture(); }

        public string HelpText { get => "Send a message to a specific person.\r\n \r\nSyntax: tell <person> <message>"; }

        private World _world;

        public TellCommand(World world)
        {
            _world = world;
        }

        public object[] ParseCommand(Living commandIssuer, string input)
        {
            input = this.StripKeyword(input);

            // TODO: This is a bad way to do things. What if we want to tell "captain smith" something? 
            // Really should have a way to match things in a room.
            if (string.IsNullOrWhiteSpace(input)) { return null; }
            var firstSpace = input.IndexOf(" ");
            if (firstSpace == -1) { return null; }

            return new object[] { input.Substring(0, firstSpace).Trim(), input.Substring(firstSpace).Trim() };
        }

        public void DoCommand(Living commandIssuer, object[] commandArgs)
        {
            if (commandArgs == null || commandArgs.Length != 2)
            {
                commandIssuer.ReceiveMessage("Tell who what now?");
                return;
            }

            string recipientName = ((string)commandArgs[0]).ToLower();
            var recipient = _world.Players.FirstOrDefault(p => p.PlayerName.ToLower() == recipientName);

            if (recipient == null)
            {
                commandIssuer.ReceiveMessage(string.Format("Could not find {0}.", (string)commandArgs[0]));
                return;
            }

            commandIssuer.Reveal(); // talking ends hiding, before the words are heard

            string text;
            bool shortened = CommandExtensions.TruncateMessage((string)commandArgs[1], out text);

            string recipientMessage = string.Format("{0} tells you: {1}", commandIssuer.DisplayName, text);
            string myMessage = string.Format("You tell {0}: {1}", recipient.DisplayName, text);

            recipient.ReceiveMessage(recipientMessage, OutputChannel.Tell);
            commandIssuer.ReceiveMessage(myMessage, OutputChannel.Tell);
            if (shortened) { commandIssuer.ReceiveMessage(CommandExtensions.MessageShortenedNotice); }
        }
    }
}