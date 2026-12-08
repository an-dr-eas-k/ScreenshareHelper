using System.Drawing;
using Vortice.Direct3D11;

namespace ScreenshareHelper.Capture
{
    /// <summary>The latest monitor frame as a GPU texture, for renderers that never read the pixels back to the CPU.</summary>
    internal sealed class GpuFrame
    {
        public GpuFrame(ID3D11Device device, ID3D11DeviceContext context, ID3D11Texture2D texture, Rectangle source, Point sourceOffset)
        {
            Device = device;
            Context = context;
            Texture = texture;
            Source = source;
            SourceOffset = sourceOffset;
        }

        public ID3D11Device Device { get; }
        public ID3D11DeviceContext Context { get; }

        /// <summary>The whole monitor, valid until the next capture call.</summary>
        public ID3D11Texture2D Texture { get; }

        /// <summary>The part of the shared area that lies on the monitor, in texture (= monitor) coordinates.</summary>
        public Rectangle Source { get; }

        /// <summary>Where <see cref="Source"/> starts inside the shared area (not 0 if the area reaches beyond the monitor).</summary>
        public Point SourceOffset { get; }
    }
}
