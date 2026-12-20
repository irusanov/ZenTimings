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

        /// <summary>
        /// Passed to <see cref="CoreOptions.LoadInpOutDriver"/>: whether the core loads the InpOut driver. Set before the
        /// first access to <see cref="Instance"/>.
        /// </summary>
        public static bool LoadInpOutDriver { get; set; } = true;

        // One-shot clients finish startup SPD acquisition before disposing the core.
        public static bool SpdLoadInBackground { get; set; } = true;

        /// <summary>The core when it has been created, null otherwise; never creates it.</summary>
        public static Cpu Existing => instance;

        public static Cpu Instance
        {
            get
            {
                if (instance == null)
                    instance = new Cpu(new CoreOptions
                    {
                        InitProgress = InitProgress,
                        VerboseProgress = VerboseProgress,
                        LoadInpOutDriver = LoadInpOutDriver,
                        SpdLoadInBackground = SpdLoadInBackground
                    });

                return instance;
            }
        }
    }
}
