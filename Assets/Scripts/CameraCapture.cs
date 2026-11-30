using UnityEngine;
using System.IO;

public class CameraCapture : MonoBehaviour
{
    public Camera targetCamera;

    public int width = 640;
    public int height = 360;

    // Optional frame dump for debugging. Keep it outside Assets so Unity's
    // asset importer cannot lock the file while frames are being replaced.
    public bool saveDebugFrame = false;

    // How often we attempt a new detection.
    // 0.3 = approximately 3.3 requests/sec.
    public float detectionInterval = 0.3f;
    public float CurrentSteering { get; private set; }
    public float FrontDistance { get; private set; }

    private DetectionClient detectionClient;

    private float timer = 0f;

    // Prevent sending another image while the previous
    // request is still being processed.
    private bool waitingForDetection = false;

    void Start()
    {
        detectionClient = GetComponent<DetectionClient>();

        if (detectionClient == null)
        {
            Debug.LogError(
                "DetectionClient component not found on MLSystem!"
            );
        }
        else
        {
            Debug.Log(
                "DetectionClient found successfully."
            );
        }
    }

    void Update()
    {
        if (detectionClient == null)
            return;

        // Don't start another request while one is running.
        if (waitingForDetection)
            return;

        timer += Time.deltaTime;

        if (timer >= detectionInterval)
        {
            timer = 0f;

            CaptureImage();
        }
    }

    void CaptureImage()
    {
        if (targetCamera == null)
        {
            Debug.LogError("CameraCapture has no target camera assigned.");
            waitingForDetection = false;
            return;
        }

        waitingForDetection = true;

        RenderTexture rt = new RenderTexture(
            width,
            height,
            24
        );

        Texture2D image = new Texture2D(
            width,
            height,
            TextureFormat.RGB24,
            false
        );

        bool wasActive = targetCamera.gameObject.activeSelf;
        bool wasEnabled = targetCamera.enabled;
        AudioListener captureListener = targetCamera.GetComponent<AudioListener>();
        bool listenerWasEnabled = captureListener != null && captureListener.enabled;
        RenderTexture previousRenderTexture = RenderTexture.active;
        System.Exception captureException = null;

        try
        {
            if (!wasActive)
                targetCamera.gameObject.SetActive(true);

            targetCamera.enabled = false;
            if (captureListener != null)
                captureListener.enabled = false;

            targetCamera.targetTexture = rt;
            RenderTexture.active = rt;
            targetCamera.Render();

            image.ReadPixels(
                new Rect(0, 0, width, height),
                0,
                0
            );
        }
        catch (System.Exception exception)
        {
            captureException = exception;
        }
        finally
        {
            targetCamera.targetTexture = null;
            RenderTexture.active = previousRenderTexture;
            targetCamera.enabled = wasEnabled;

            if (captureListener != null)
                captureListener.enabled = listenerWasEnabled;

            if (!wasActive)
                targetCamera.gameObject.SetActive(false);
        }

        if (captureException != null)
        {
            waitingForDetection = false;
            Destroy(rt);
            Destroy(image);
            Debug.LogError("Could not capture camera frame: " + captureException);
            return;
        }

        try
        {
            image.Apply();
            byte[] bytes = image.EncodeToJPG();

            // Send image to detection server.
            detectionClient.SendImage(bytes, OnDetectionFinished);

            if (saveDebugFrame)
                SaveDebugFrame(bytes);
        }
        catch (System.Exception exception)
        {
            waitingForDetection = false;
            Debug.LogError("Could not prepare or send camera frame: " + exception);
        }
        finally
        {
            Destroy(rt);
            Destroy(image);
        }
    }

    private void SaveDebugFrame(byte[] bytes)
    {
        string path = Path.Combine(Application.persistentDataPath, "captured_frame.jpg");
        try
        {
            File.WriteAllBytes(path, bytes);
            Debug.Log("Saved debug frame to " + path);
        }
        catch (IOException exception)
        {
            Debug.LogWarning("Could not save optional debug frame: " + exception.Message);
        }
    }

    // Called when the server has finished processing
    // the current frame.
    void OnDetectionFinished()
    {
        waitingForDetection = false;
    }
}
