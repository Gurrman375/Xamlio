using System;
using System.Numerics;
using System.Runtime.InteropServices;
using LibVLCSharp.Shared;
using SharpGen.Runtime;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Xamlio.Services;

namespace Xamlio.Controls
{
    public sealed class XamlioVideoViewInitializedEventArgs : EventArgs
    {
        public string[] SwapChainOptions { get; private set; }

        public XamlioVideoViewInitializedEventArgs(string[] swapChainOptions)
        {
            SwapChainOptions = swapChainOptions;
        }
    }

    public sealed class XamlioVideoView : SwapChainPanel
    {
        private const int MaxTextureDimension = 16384;
        private static readonly Guid SwapChainWidth =
            new Guid("f1b59347-1643-411a-ad6b-c780177a06b6");
        private static readonly Guid SwapChainHeight =
            new Guid("6ea976a0-9d60-4bb7-a5a9-7dd1187fc9bd");

        private ID3D11Device _d3d11Device;
        private ID3D11DeviceContext _d3d11Context;
        private IDXGISwapChain1 _swapChain;
        private DriverType _driverType;
        private bool _loaded;
        private bool _isRecreating;
        private bool _isDisposed;

        public bool PreferWarp { get; set; }

        public bool IsGraphicsMemoryHigh(double thresholdPercent)
        {
            try
            {
                if (_d3d11Device == null)
                    return false;

                using (var dxgiDevice = _d3d11Device.QueryInterface<IDXGIDevice1>())
                {
                    IDXGIAdapter adapter;
                    dxgiDevice.GetAdapter(out adapter);
                    using (adapter)
                    using (var adapter3 = adapter.QueryInterface<IDXGIAdapter3>())
                    {
                        var info = adapter3.QueryVideoMemoryInfo(0, MemorySegmentGroup.Local);
                        if (info.Budget <= 0)
                            return false;

                        var usagePercent = info.CurrentUsage / (double)info.Budget * 100.0;
                        AppLog.WriteLine("[GraphicsMemory] pressure-check, usageMb=" +
                            (info.CurrentUsage / (1024.0 * 1024.0)).ToString("F1") +
                            ", budgetMb=" +
                            (info.Budget / (1024.0 * 1024.0)).ToString("F1") +
                            ", usagePercent=" + usagePercent.ToString("F1") +
                            ", thresholdPercent=" + thresholdPercent.ToString("F1"));
                        return usagePercent >= thresholdPercent;
                    }
                }
            }
            catch (Exception ex)
            {
                AppLog.WriteLine("[GraphicsMemory] pressure-check unavailable: " +
                    ex.GetType().Name + ": " + ex.Message);
                return false;
            }
        }

        public static readonly DependencyProperty MediaPlayerProperty =
            DependencyProperty.Register(
                "MediaPlayer",
                typeof(MediaPlayer),
                typeof(XamlioVideoView),
                new PropertyMetadata(null));

        public MediaPlayer MediaPlayer
        {
            get { return (MediaPlayer)GetValue(MediaPlayerProperty); }
            set { SetValue(MediaPlayerProperty, value); }
        }

        public event EventHandler<XamlioVideoViewInitializedEventArgs> Initialized;

        public void LogGraphicsDiagnostics(string reason)
        {
            try
            {
                if (_d3d11Device == null)
                {
                    AppLog.WriteLine("[GraphicsDiagnostics] reason=" + reason +
                        ", device=null, surfaceLoaded=" + _loaded);
                    return;
                }

                var removedReason = _d3d11Device.DeviceRemovedReason;
                AppLog.WriteLine("[GraphicsDiagnostics] reason=" + reason +
                    ", driver=" + _driverType +
                    ", surfaceLoaded=" + _loaded +
                    ", surfaceSize=" + ActualWidth.ToString("F0") + "x" +
                    ActualHeight.ToString("F0") +
                    ", deviceRemovedReason=0x" + removedReason.Code.ToString("X8") +
                    ", deviceRemovedSuccess=" + removedReason.Success);

                using (var dxgiDevice = _d3d11Device.QueryInterface<IDXGIDevice1>())
                {
                    IDXGIAdapter adapter;
                    dxgiDevice.GetAdapter(out adapter);
                    using (adapter)
                    using (var adapter3 = adapter.QueryInterface<IDXGIAdapter3>())
                    {
                        LogVideoMemory(adapter3, reason, MemorySegmentGroup.Local);
                        LogVideoMemory(adapter3, reason, MemorySegmentGroup.NonLocal);
                    }
                }
            }
            catch (Exception ex)
            {
                AppLog.WriteLine("[GraphicsDiagnostics] unavailable, reason=" + reason +
                    ", exception=" + ex.GetType().Name + ": " + ex.Message);
            }
        }

        public void ReleaseSurfaceForNavigation()
        {
            _isDisposed = true;
            AppLog.WriteLine("[VideoSurface] releasing surface for navigation");
            DestroySwapChain();
        }

        public void ReinitializeSurface()
        {
            _isDisposed = false;
            AppLog.WriteLine("[VideoSurface] reinitializing surface; preferWarp=" + PreferWarp);
            CreateSwapChain();
        }

        private static void LogVideoMemory(
            IDXGIAdapter3 adapter,
            string reason,
            MemorySegmentGroup segmentGroup)
        {
            var info = adapter.QueryVideoMemoryInfo(0, segmentGroup);
            const double megabyte = 1024.0 * 1024.0;
            var budgetMb = info.Budget / megabyte;
            var usageMb = info.CurrentUsage / megabyte;
            var availableMb = info.AvailableForReservation / megabyte;
            var usagePercent = info.Budget > 0
                ? info.CurrentUsage / (double)info.Budget * 100.0
                : 0.0;

            AppLog.WriteLine("[GraphicsMemory] reason=" + reason +
                ", segment=" + segmentGroup +
                ", usageMb=" + usageMb.ToString("F1") +
                ", budgetMb=" + budgetMb.ToString("F1") +
                ", availableForReservationMb=" + availableMb.ToString("F1") +
                ", usagePercent=" + usagePercent.ToString("F1"));
        }

        public XamlioVideoView()
        {
            Loaded += OnLoaded;
            Unloaded += OnUnloaded;
            SizeChanged += OnSizeChanged;
            CompositionScaleChanged += OnCompositionScaleChanged;
        }

        private void OnLoaded(object sender, RoutedEventArgs e)
        {
            _isDisposed = false;
            CreateSwapChain();
        }

        private void OnUnloaded(object sender, RoutedEventArgs e)
        {
            DestroySwapChain();
        }

        private void OnSizeChanged(object sender, SizeChangedEventArgs e)
        {
            if (_loaded)
                TryExecuteUpdate(UpdateSize);
            else
                CreateSwapChain();
        }

        private void OnCompositionScaleChanged(SwapChainPanel sender, object args)
        {
            if (_loaded)
                TryExecuteUpdate(UpdateScale);
            else
                CreateSwapChain();
        }

        private void TryExecuteUpdate(Action updateAction)
        {
            try
            {
                updateAction();
            }
            catch (Exception ex) when (ex is ObjectDisposedException || IsGraphicsException(ex))
            {
                AppLog.WriteLine("[VideoSurface] update failed; recreating surface: " + ex.Message);
                RecoverSwapChain();
            }
        }

        private void RecoverSwapChain()
        {
            if (_isRecreating || _isDisposed)
                return;

            _isRecreating = true;
            try
            {
                DestroySwapChain();
                CreateSwapChain();
            }
            finally
            {
                _isRecreating = false;
            }
        }

        private void CreateSwapChain()
        {
            if (_isDisposed || _loaded || !HasValidSurfaceSize())
                return;

            uint width = (uint)Clamp(
                Math.Round(ActualWidth * CompositionScaleX), 1.0, MaxTextureDimension);
            uint height = (uint)Clamp(
                Math.Round(ActualHeight * CompositionScaleY), 1.0, MaxTextureDimension);

            AppLog.WriteLine("[VideoSurface] creating Vortice swap chain " + width + "x" + height);

            var initialized = PreferWarp
                ? TryInitializeSwapChain(DriverType.Warp, width, height) ||
                  TryInitializeSwapChain(DriverType.Hardware, width, height)
                : TryInitializeSwapChain(DriverType.Hardware, width, height) ||
                  TryInitializeSwapChain(DriverType.Warp, width, height);

            if (!initialized)
            {
                AppLog.WriteLine("[VideoSurface] hardware and WARP swap-chain creation failed");
                DestroySwapChain();
            }
        }

        private bool TryInitializeSwapChain(DriverType driverType, uint width, uint height)
        {
            try
            {
                Result result = D3D11.D3D11CreateDevice(
                    null,
                    driverType,
                    DeviceCreationFlags.BgraSupport,
                    null,
                    out _d3d11Device,
                    out _d3d11Context);

                if (!result.Success || _d3d11Device == null || _d3d11Context == null)
                {
                    AppLog.WriteLine("[VideoSurface] D3D11CreateDevice failed: " + result.Code);
                    CleanUpDevice();
                    return false;
                }

                using (IDXGIDevice1 dxgiDevice = _d3d11Device.QueryInterface<IDXGIDevice1>())
                {
                    IDXGIAdapter adapter;
                    dxgiDevice.GetAdapter(out adapter);
                    using (adapter)
                    using (IDXGIFactory2 dxgiFactory = adapter.GetParent<IDXGIFactory2>())
                    {
                        var description = new SwapChainDescription1
                        {
                            Width = (int)width,
                            Height = (int)height,
                            Format = Format.B8G8R8A8_UNorm,
                            Stereo = false,
                            SampleDescription = new SampleDescription(1, 0),
                            BufferUsage = Usage.RenderTargetOutput,
                            BufferCount = 2,
                            SwapEffect = SwapEffect.FlipSequential,
                            Scaling = Scaling.Stretch,
                            AlphaMode = AlphaMode.Unspecified
                        };

                        _swapChain = dxgiFactory.CreateSwapChainForComposition(
                            _d3d11Device, description);
                    }

                    dxgiDevice.MaximumFrameLatency = 1;
                }

                this.SetSwapChain(_swapChain.NativePointer);
                _loaded = true;
                _driverType = driverType;
                UpdateScale();
                UpdateSize();

                var options = new[]
                {
                    "--winrt-d3dcontext=0x" + _d3d11Context.NativePointer.ToString("x"),
                    "--winrt-swapchain=0x" + _swapChain.NativePointer.ToString("x")
                };

                AppLog.WriteLine("[VideoSurface] Vortice swap chain attached; driver=" + driverType);
                var handler = Initialized;
                if (handler != null)
                    handler(this, new XamlioVideoViewInitializedEventArgs(options));
                return true;
            }
            catch (Exception ex) when (ex is ObjectDisposedException || IsGraphicsException(ex))
            {
                AppLog.WriteLine("[VideoSurface] swap-chain creation failed: " + ex.Message);
                DestroySwapChain();
                return false;
            }
        }

        private unsafe void UpdateSize()
        {
            if (!_loaded || _swapChain == null || !HasValidSurfaceSize())
                return;

            int width = (int)Clamp(
                Math.Round(ActualWidth * CompositionScaleX), 1.0, MaxTextureDimension);
            int height = (int)Clamp(
                Math.Round(ActualHeight * CompositionScaleY), 1.0, MaxTextureDimension);
            _swapChain.SetPrivateData(SwapChainWidth, sizeof(int), new IntPtr(&width));
            _swapChain.SetPrivateData(SwapChainHeight, sizeof(int), new IntPtr(&height));
        }

        private void UpdateScale()
        {
            if (!_loaded || _swapChain == null ||
                !IsPositiveFinite(CompositionScaleX) || !IsPositiveFinite(CompositionScaleY))
                return;

            using (IDXGISwapChain2 swapChain2 = _swapChain.QueryInterface<IDXGISwapChain2>())
            {
                var matrix = new Matrix3x2(
                    1.0f / (float)CompositionScaleX,
                    0.0f,
                    0.0f,
                    1.0f / (float)CompositionScaleY,
                    0.0f,
                    0.0f);
                swapChain2.MatrixTransform = matrix;
            }
        }

        private void DestroySwapChain()
        {
            if (_loaded || _swapChain != null || _d3d11Device != null)
                AppLog.WriteLine("[VideoSurface] detaching and disposing Vortice swap chain");

            try
            {
                this.SetSwapChain(IntPtr.Zero);
            }
            catch (Exception ex) when (ex is ObjectDisposedException || IsGraphicsException(ex))
            {
                AppLog.WriteLine("[VideoSurface] swap-chain detach failed during teardown: " + ex.Message);
            }

            CleanUpDevice();
        }

        private void CleanUpDevice()
        {
            if (_d3d11Context != null)
            {
                try
                {
                    _d3d11Context.ClearState();
                    _d3d11Context.Flush();
                    AppLog.WriteLine("[VideoSurface] D3D11 context flushed before disposal");
                }
                catch (Exception ex)
                {
                    AppLog.WriteLine("[VideoSurface] D3D11 context flush failed: " + ex.Message);
                }
            }

            if (_swapChain != null)
                _swapChain.Dispose();
            if (_d3d11Context != null)
                _d3d11Context.Dispose();
            if (_d3d11Device != null)
                _d3d11Device.Dispose();

            _swapChain = null;
            _d3d11Context = null;
            _d3d11Device = null;
            _driverType = default(DriverType);
            _loaded = false;
        }

        private bool HasValidSurfaceSize()
        {
            return IsPositiveFinite(ActualWidth) && IsPositiveFinite(ActualHeight) &&
                IsPositiveFinite(CompositionScaleX) && IsPositiveFinite(CompositionScaleY);
        }

        private static bool IsPositiveFinite(double value)
        {
            return !double.IsNaN(value) && !double.IsInfinity(value) && value > 0;
        }

        private static double Clamp(double value, double min, double max)
        {
            return Math.Max(min, Math.Min(max, value));
        }

        private static bool IsGraphicsException(Exception ex)
        {
            return ex is SharpGenException || ex is COMException || ex is OutOfMemoryException;
        }
    }
}
