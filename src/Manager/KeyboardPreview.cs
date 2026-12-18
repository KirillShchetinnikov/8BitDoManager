using System.Windows.Media;

namespace BitDo.Manager;

// Share the editor's layout and vector artwork without duplicating buttons or their live state.
internal static class KeyboardPreview
{
    internal static readonly DrawingImage Image = Create();

    private static DrawingImage Create()
    {
        var board = new DrawingGroup();
        using (var dc = board.Open())
        {
            Housing.DrawBoard(dc);
            foreach (var cap in RetroLayout.Board)
            {
                var bounds = RetroArt.KeyBounds(cap);
                dc.PushTransform(new TranslateTransform(bounds.Left, bounds.Top));
                RetroArt.DrawKey(dc, cap);
                dc.Pop();
            }
        }
        var image = new DrawingImage(board);
        image.Freeze();
        return image;
    }
}
