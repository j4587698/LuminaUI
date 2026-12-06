using Android.Graphics;
using Android.Opengl;
using Android.Views;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.OpenGL;
using Avalonia.OpenGL.Controls;
using Avalonia.Threading;
using Java.Nio;

namespace LuminaUI.Video.Android;

internal sealed class AndroidVideoVisual(AndroidVideoPlayer owner) : OpenGlControlBase
{
    private const int ExternalTexture = 0x8D65;
    private SurfaceTexture? texture;
    private Surface? surface;
    private FrameListener? listener;
    private FloatBuffer? vertices;
    private int textureId, program, position, texCoord, matrixUniform;
    private int active, pending, generation;
    private bool hasFrame;
    private readonly float[] transform = new float[16];
    private int videoWidth, videoHeight;
    private float pixelRatio = 1;
    private Stretch stretch = Stretch.Uniform;

    public Stretch Stretch { get => stretch; set { stretch = value; RequestNextFrameRendering(); } }

    public void SetVideoSize(int width, int height, float ratio)
    {
        if (videoWidth == width && videoHeight == height && pixelRatio == ratio) return;
        videoWidth = width;
        videoHeight = height;
        pixelRatio = ratio > 0 ? ratio : 1;
        RequestNextFrameRendering();
    }

    public void ClearFrame()
    {
        hasFrame = false;
        Interlocked.Exchange(ref pending, 0);
        RequestNextFrameRendering();
    }

    public void Stop()
    {
        Interlocked.Increment(ref generation);
        Volatile.Write(ref active, 0);
        texture?.SetOnFrameAvailableListener(null);
    }

    protected override void OnOpenGlInit(GlInterface gl)
    {
        try
        {
            int[] ids = new int[1];
            GLES20.GlGenTextures(1, ids, 0);
            textureId = ids[0];
            GLES20.GlBindTexture(ExternalTexture, textureId);
            GLES20.GlTexParameteri(ExternalTexture, GLES20.GlTextureMinFilter, GLES20.GlLinear);
            GLES20.GlTexParameteri(ExternalTexture, GLES20.GlTextureMagFilter, GLES20.GlLinear);
            GLES20.GlTexParameteri(ExternalTexture, GLES20.GlTextureWrapS, GLES20.GlClampToEdge);
            GLES20.GlTexParameteri(ExternalTexture, GLES20.GlTextureWrapT, GLES20.GlClampToEdge);
            texture = new SurfaceTexture(textureId);
            listener = new FrameListener(this);
            texture.SetOnFrameAvailableListener(listener);
            surface = new Surface(texture);
            program = BuildProgram();
            position = GLES20.GlGetAttribLocation(program, "position");
            texCoord = GLES20.GlGetAttribLocation(program, "texCoord");
            matrixUniform = GLES20.GlGetUniformLocation(program, "transform");
            float[] data = [-1, -1, 0, 0, 1, -1, 1, 0, -1, 1, 0, 1, 1, 1, 1, 1];
            vertices = ByteBuffer.AllocateDirect(data.Length * 4)!.Order(ByteOrder.NativeOrder()!)!.AsFloatBuffer()!;
            vertices.Put(data);
            vertices.Position(0);
            Volatile.Write(ref active, 1);
            int current = Interlocked.Increment(ref generation);
            var readySurface = surface;
            Dispatcher.UIThread.Post(() =>
            {
                if (Volatile.Read(ref active) != 0 && current == Volatile.Read(ref generation))
                    owner.SetSurface(readySurface);
            });
        }
        catch (Exception ex)
        {
            Cleanup(deleteGl: true);
            Dispatcher.UIThread.Post(() => owner.SurfaceFailed(ex));
        }
    }

    protected override void OnOpenGlRender(GlInterface gl, int fb)
    {
        if (texture is null || vertices is null || program == 0) return;
        try
        {
            if (Interlocked.Exchange(ref pending, 0) != 0)
            {
                texture.UpdateTexImage();
                texture.GetTransformMatrix(transform);
                hasFrame = true;
            }
            GLES20.GlBindFramebuffer(GLES20.GlFramebuffer, fb);
            var scaling = TopLevel.GetTopLevel(this)?.RenderScaling ?? 1;
            var width = Math.Max(1, (int)(Bounds.Width * scaling));
            var height = Math.Max(1, (int)(Bounds.Height * scaling));
            GLES20.GlViewport(0, 0, width, height);
            GLES20.GlClearColor(0, 0, 0, 1);
            GLES20.GlClear(GLES20.GlColorBufferBit);
            if (!hasFrame || videoWidth <= 0 || videoHeight <= 0) return;
            double sourceWidth = videoWidth * (double)pixelRatio;
            double sourceHeight = videoHeight;
            double sx = width / sourceWidth, sy = height / sourceHeight;
            if (stretch != Stretch.Fill)
            {
                double scale = stretch switch
                {
                    Stretch.None => scaling,
                    Stretch.UniformToFill => Math.Max(sx, sy),
                    _ => Math.Min(sx, sy)
                };
                int w = Math.Max(1, (int)(sourceWidth * scale));
                int h = Math.Max(1, (int)(sourceHeight * scale));
                GLES20.GlViewport((width - w) / 2, (height - h) / 2, w, h);
            }
            GLES20.GlUseProgram(program);
            GLES20.GlActiveTexture(GLES20.GlTexture0);
            GLES20.GlBindTexture(ExternalTexture, textureId);
            GLES20.GlUniformMatrix4fv(matrixUniform, 1, false, transform, 0);
            vertices.Position(0);
            GLES20.GlVertexAttribPointer(position, 2, GLES20.GlFloat, false, 16, vertices);
            vertices.Position(2);
            GLES20.GlVertexAttribPointer(texCoord, 2, GLES20.GlFloat, false, 16, vertices);
            GLES20.GlEnableVertexAttribArray(position);
            GLES20.GlEnableVertexAttribArray(texCoord);
            GLES20.GlDrawArrays(GLES20.GlTriangleStrip, 0, 4);
            GLES20.GlDisableVertexAttribArray(position);
            GLES20.GlDisableVertexAttribArray(texCoord);
        }
        catch (Exception ex)
        {
            Stop();
            Dispatcher.UIThread.Post(() => owner.SurfaceFailed(ex));
        }
    }

    protected override void OnOpenGlDeinit(GlInterface gl) => Cleanup(deleteGl: true);
    protected override void OnOpenGlLost()
    {
        Cleanup(deleteGl: false);
        owner.SurfaceFailed(new InvalidOperationException("The OpenGL video context was lost."));
    }

    private void Cleanup(bool deleteGl)
    {
        Stop();
        owner.SetSurface(null);
        surface?.Release();
        texture?.Release();
        surface?.Dispose();
        texture?.Dispose();
        listener?.Dispose();
        vertices?.Dispose();
        surface = null;
        texture = null;
        listener = null;
        vertices = null;
        hasFrame = false;
        if (deleteGl)
        {
            if (program != 0) GLES20.GlDeleteProgram(program);
            if (textureId != 0) GLES20.GlDeleteTextures(1, [textureId], 0);
        }
        program = textureId = 0;
    }

    private static int BuildProgram()
    {
        const string vertex = "attribute vec4 position; attribute vec4 texCoord; uniform mat4 transform; varying vec2 uv; void main(){ gl_Position=position; uv=(transform*texCoord).xy; }";
        const string fragment = "#extension GL_OES_EGL_image_external : require\nprecision mediump float; varying vec2 uv; uniform samplerExternalOES image; void main(){ gl_FragColor=texture2D(image,uv); }";
        static int Compile(int kind, string source)
        {
            int shader = GLES20.GlCreateShader(kind);
            GLES20.GlShaderSource(shader, source);
            GLES20.GlCompileShader(shader);
            int[] status = new int[1];
            GLES20.GlGetShaderiv(shader, GLES20.GlCompileStatus, status, 0);
            if (status[0] == 0)
            {
                var message = GLES20.GlGetShaderInfoLog(shader);
                GLES20.GlDeleteShader(shader);
                throw new InvalidOperationException(message);
            }
            return shader;
        }
        int vs = Compile(GLES20.GlVertexShader, vertex);
        int fs = 0, result = 0;
        try
        {
            fs = Compile(GLES20.GlFragmentShader, fragment);
            result = GLES20.GlCreateProgram();
            GLES20.GlAttachShader(result, vs);
            GLES20.GlAttachShader(result, fs);
            GLES20.GlLinkProgram(result);
            int[] linked = new int[1];
            GLES20.GlGetProgramiv(result, GLES20.GlLinkStatus, linked, 0);
            if (linked[0] == 0) throw new InvalidOperationException(GLES20.GlGetProgramInfoLog(result));
            return result;
        }
        catch
        {
            if (result != 0) GLES20.GlDeleteProgram(result);
            throw;
        }
        finally
        {
            GLES20.GlDeleteShader(vs);
            if (fs != 0) GLES20.GlDeleteShader(fs);
        }
    }

    private sealed class FrameListener(AndroidVideoVisual owner) : Java.Lang.Object, SurfaceTexture.IOnFrameAvailableListener
    {
        public void OnFrameAvailable(SurfaceTexture? surfaceTexture)
        {
            if (Volatile.Read(ref owner.active) == 0) return;
            if (Interlocked.Exchange(ref owner.pending, 1) != 0) return;
            int current = Volatile.Read(ref owner.generation);
            Dispatcher.UIThread.Post(() =>
            {
                if (Volatile.Read(ref owner.active) != 0 && current == Volatile.Read(ref owner.generation))
                    owner.RequestNextFrameRendering();
            });
        }
    }
}
