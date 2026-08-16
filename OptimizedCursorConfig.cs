using TerrariaModder.Core.Config;

namespace OptimizedCursor
{
    public class OptimizedCursorConfig : ModConfig
    {
        public override int Version => 1;

        [Client, Label("Enabled"), Description("Show the cursor as a hardware (OS) cursor so it moves at your monitor's refresh rate instead of the game's FPS.")]
        public bool Enabled { get; set; } = true;

        [Client, Label("Animate color pulse"), Description("Rebuild the hardware cursor every frame to match vanilla's pulsing cursor color animation. Costs a little CPU; off = steady cursor color.")]
        public bool AnimateColorPulse { get; set; } = false;
    }
}
