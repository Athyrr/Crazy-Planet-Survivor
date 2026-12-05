using UnityEngine;

/// <summary>Turns a Unity quad (visible face toward local -Z) to face the main camera, keeping a local roll.</summary>
public class FaceCamera : MonoBehaviour
{
    [Tooltip("Roll around the view axis, degrees.")]
    public float Roll;

    private void LateUpdate()
    {
        Camera cam = Camera.main;
        if (cam == null)
            return;
        Vector3 toQuad = transform.position - cam.transform.position;
        if (toQuad.sqrMagnitude < 1e-6f)
            return;
        transform.rotation = Quaternion.LookRotation(toQuad, cam.transform.up) * Quaternion.Euler(0f, 0f, Roll);
    }
}
