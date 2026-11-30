using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace MUD.Core.Deployment
{
    /// <summary>What the page may update. A fixed set: the request carries this and nothing else.</summary>
    public enum UpdateTarget { Core, Web }
}
