using System;
using ZenStates.Core;

namespace ZenTimings.Common
{
    internal sealed class CpuSingleton
    {
        private static Cpu instance = null;
        private CpuSingleton() { }
        public static InitProgressHandler InitProgress { get; set; }

        /// <summary>
        /// Passed to <see cref="CoreOptions.VerboseProgress"/>: whether the core reports each of its initialization stages
        /// to <see cref="InitProgress"/>. Off; set to true to show them on the splash screen again.
        /// </summary>
        public static bool VerboseProgress { get; set; } = false;

        /// <summary>The core when it has been created, null otherwise; never creates it.</summary>
        public static Cpu Existing => instance;

        public static Cpu Instance
        {
            get
            {
                if (instance == null)
                    instance = new Cpu(new CoreOptions { InitProgress = InitProgress, VerboseProgress = VerboseProgress });

                return instance;
            }
        }
    }
}
