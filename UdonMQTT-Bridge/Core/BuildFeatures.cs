namespace UdonMQTT
{
    /// <summary>
    /// Features chosen at build time. Keyboard ingress (lines typed into the VRChat window with
    /// PostMessage(WM_CHAR), plus the keyboard fallback of the MIDI ingress) is compiled in only with the
    /// MSBuild property KeyboardIngress=true; the default build sends over MIDI only.
    /// </summary>
    internal static class BuildFeatures
    {
#if KEYBOARD_INGRESS
        public static readonly bool KeyboardIngress = true;
#else
        public static readonly bool KeyboardIngress = false;
#endif
    }
}
