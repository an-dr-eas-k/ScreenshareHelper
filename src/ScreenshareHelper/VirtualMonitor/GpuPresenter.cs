using System;
using System.Drawing;
using System.Runtime.InteropServices;
using Vortice;
using Vortice.Direct3D11;
using Vortice.DXGI;

namespace ScreenshareHelper.VirtualMonitor
{
    /// <summary>
    /// Shows a GPU texture scaled into a window: the D3D11 video processor scales on the GPU straight into a swap chain
    /// of the window, so the pixels never go through the CPU. The swap chain is GDI compatible, which lets the caller
    /// still draw the mouse pointer and messages on top with GDI.
    /// </summary>
    internal sealed class GpuPresenter : IDisposable
    {
        private const uint SwapChainFlagGdiCompatible = 4;

        private readonly ID3D11Device device;
        private readonly ID3D11DeviceContext context;
        private readonly ID3D11VideoDevice videoDevice;
        private readonly ID3D11VideoContext videoContext;
        private readonly IDXGISwapChain1 swapChain;
        private readonly ID3D11Texture2D backBuffer;
        private ID3D11VideoProcessorOutputView outputView;

        private ID3D11VideoProcessorEnumerator enumerator;
        private ID3D11VideoProcessor processor;
        private ID3D11VideoProcessorInputView inputView;
        private ID3D11Texture2D inputTexture;
        private Size inputSize;

        public GpuPresenter(ID3D11Device device, ID3D11DeviceContext context, IntPtr hwnd, Size size)
        {
            this.device = device;
            this.context = context;
            Size = size;
            videoDevice = device.QueryInterface<ID3D11VideoDevice>();
            videoContext = context.QueryInterface<ID3D11VideoContext>();

            using (var dxgiDevice = device.QueryInterface<IDXGIDevice>())
            using (var adapter = dxgiDevice.GetAdapter())
            using (var factory = adapter.GetParent<IDXGIFactory2>())
            {
                swapChain = factory.CreateSwapChainForHwnd(device, hwnd, new SwapChainDescription1
                {
                    Width = (uint)size.Width,
                    Height = (uint)size.Height,
                    Format = Format.B8G8R8A8_UNorm,
                    SampleDescription = new SampleDescription(1, 0),
                    BufferUsage = Usage.RenderTargetOutput,
                    BufferCount = 1,
                    SwapEffect = SwapEffect.Discard,
                    Flags = (SwapChainFlags)SwapChainFlagGdiCompatible,
                });
                factory.MakeWindowAssociation(hwnd, WindowAssociationFlags.IgnoreAll);
            }

            backBuffer = swapChain.GetBuffer<ID3D11Texture2D>(0);
            EnsureProcessor(size, size);
        }

        public ID3D11Device Device => device;

        /// <summary>Size of the window (client area) this was created for.</summary>
        public Size Size { get; }

        /// <summary>
        /// Scales <paramref name="source"/> (a part of <paramref name="texture"/>) into <paramref name="dest"/> (window
        /// coordinates, black elsewhere), lets <paramref name="overlay"/> draw on top with GDI and presents.
        /// </summary>
        public void Present(ID3D11Texture2D texture, Rectangle source, Rectangle dest, Action<IntPtr> overlay)
        {
            var textureSize = new Size((int)texture.Description.Width, (int)texture.Description.Height);
            if (inputView == null || !ReferenceEquals(inputTexture, texture) || inputSize != textureSize)
                CreateInputView(texture, textureSize);

            videoContext.VideoProcessorSetStreamSourceRect(processor, 0, true, ToRaw(source));
            videoContext.VideoProcessorSetStreamDestRect(processor, 0, true, ToRaw(dest));
            videoContext.VideoProcessorSetOutputTargetRect(processor, true, ToRaw(new Rectangle(Point.Empty, Size)));
            videoContext.VideoProcessorSetOutputBackgroundColor(processor, false, new VideoColor
            {
                Rgba = new VideoColorRgba { R = 0, G = 0, B = 0, A = 1 },
            });
            videoContext.VideoProcessorSetStreamAutoProcessingMode(processor, 0, false);
            videoContext.VideoProcessorBlt(processor, outputView, 0, 1, new[]
            {
                new VideoProcessorStream { Enable = true, InputSurface = inputView },
            });

            if (overlay != null)
            {
                using var surface = backBuffer.QueryInterface<IDXGISurface1>();
                var hdc = surface.GetDC(false);
                try
                {
                    overlay(hdc);
                }
                finally
                {
                    surface.ReleaseDC(null);
                }
            }

            swapChain.Present(0, PresentFlags.None).CheckError();
        }

        private void CreateInputView(ID3D11Texture2D texture, Size textureSize)
        {
            inputView?.Dispose();
            inputView = null;
            if (inputSize != textureSize)
                EnsureProcessor(textureSize, Size);

            inputTexture = texture;
            inputSize = textureSize;
            inputView = videoDevice.CreateVideoProcessorInputView(texture, enumerator, new VideoProcessorInputViewDescription
            {
                FourCC = 0,
                ViewDimension = VideoProcessorInputViewDimension.Texture2D,
                Texture2D = new Texture2DVideoProcessorInputView { MipSlice = 0, ArraySlice = 0 },
            });
        }

        // the processor depends on the input and output size, and the output view on the processor's enumerator
        private void EnsureProcessor(Size input, Size output)
        {
            outputView?.Dispose();
            processor?.Dispose();
            enumerator?.Dispose();
            var content = new VideoProcessorContentDescription
            {
                InputFrameFormat = VideoFrameFormat.Progressive,
                InputWidth = (uint)input.Width,
                InputHeight = (uint)input.Height,
                OutputWidth = (uint)output.Width,
                OutputHeight = (uint)output.Height,
                Usage = VideoUsage.PlaybackNormal,
            };
            enumerator = videoDevice.CreateVideoProcessorEnumerator(content);
            processor = videoDevice.CreateVideoProcessor(enumerator, 0);
            outputView = videoDevice.CreateVideoProcessorOutputView(backBuffer, enumerator, new VideoProcessorOutputViewDescription
            {
                ViewDimension = VideoProcessorOutputViewDimension.Texture2D,
                Texture2D = new Texture2DVideoProcessorOutputView { MipSlice = 0 },
            });
            inputSize = input;
        }

        private static RawRect ToRaw(Rectangle r) => new RawRect(r.Left, r.Top, r.Right, r.Bottom);

        public void Dispose()
        {
            inputView?.Dispose();
            outputView?.Dispose();
            processor?.Dispose();
            enumerator?.Dispose();
            backBuffer?.Dispose();
            swapChain?.Dispose();
            videoContext?.Dispose();
            videoDevice?.Dispose();
        }
    }
}
