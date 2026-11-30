using System;
using System.Runtime.InteropServices;
using Windows.UI.Xaml.Controls;

namespace Xamlio.Controls
{
    internal static class SwapChainPanelExtensions
    {
        [ComImport]
        [Guid("f92f19d2-3ade-45a6-a20c-f6f1ea90554b")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface ISwapChainPanelNative
        {
            void SetSwapChain(IntPtr swapChain);
        }

        internal static void SetSwapChain(this SwapChainPanel panel, IntPtr swapChain)
        {
            if (panel == null)
                throw new ArgumentNullException("panel");

            var nativePanel = (ISwapChainPanelNative)(object)panel;
            nativePanel.SetSwapChain(swapChain);
        }
    }
}
