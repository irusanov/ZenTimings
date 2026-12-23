using System;

namespace ZenTimings
{
    internal static class SnapshotStartupSwitch
    {
        // Omission leaves the choice to the caller. The last occurrence wins.
        internal static bool TryRead(string[] arguments, string name, out bool? value)
        {
            value = null;
            foreach (string argument in arguments)
            {
                if (argument.Equals(name, StringComparison.OrdinalIgnoreCase))
                    value = true;
                else if (argument.StartsWith(name + "=", StringComparison.OrdinalIgnoreCase))
                {
                    string setting = argument.Substring(name.Length + 1);
                    if (setting.Equals("on", StringComparison.OrdinalIgnoreCase))
                        value = true;
                    else if (setting.Equals("off", StringComparison.OrdinalIgnoreCase))
                        value = false;
                    else
                    {
                        Console.Error.WriteLine("ZenTimings: " + name + " accepts on or off.");
                        return false;
                    }
                }
            }
            return true;
        }
    }
}
