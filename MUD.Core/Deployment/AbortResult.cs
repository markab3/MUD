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
    public enum AbortResult { Recorded, NothingToAbort, TooLate, Failed }
}
