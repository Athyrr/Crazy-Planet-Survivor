using System.Collections;
using _System.Settings;
using TMPro;
using UnityEngine;

/// <summary>Brief on-screen message when a save write fails (the error itself is in the console). Builds its own
/// overlay canvas so it shows over every screen, main menu included.</summary>
public sealed class SaveFeedbackToast : MonoBehaviour
{
    [SerializeField] private string _failureText = "Save failed";
    [SerializeField] private float _duration = 3f;

    private GameObject _canvas;
    private TextMeshProUGUI _label;
    private Coroutine _hide;

    private void Awake()
    {
        _canvas = new GameObject("SaveFeedbackCanvas", typeof(RectTransform), typeof(Canvas));
        _canvas.transform.SetParent(transform, false);
        var canvas = _canvas.GetComponent<Canvas>();
        canvas.renderMode = RenderMode.ScreenSpaceOverlay;
        canvas.sortingOrder = 1000;

        var message = new GameObject("Message", typeof(RectTransform));
        message.transform.SetParent(_canvas.transform, false);
        var rect = (RectTransform)message.transform;
        rect.anchorMin = new Vector2(0.5f, 0f);
        rect.anchorMax = new Vector2(0.5f, 0f);
        rect.pivot = new Vector2(0.5f, 0f);
        rect.anchoredPosition = new Vector2(0f, 48f);
        rect.sizeDelta = new Vector2(900f, 60f);
        _label = message.AddComponent<TextMeshProUGUI>();
        _label.alignment = TextAlignmentOptions.Center;
        _label.fontSize = 32f;
        _label.color = CpUISettings.ResultDefeatColor;
        _label.raycastTarget = false;

        _canvas.SetActive(false);
    }

    private void OnEnable() => SaveManager.Written += OnWritten;

    private void OnDisable() => SaveManager.Written -= OnWritten;

    private void OnWritten(bool success)
    {
        if (success || _canvas == null)
            return;
        _label.text = _failureText;
        _canvas.SetActive(true);
        if (_hide != null)
            StopCoroutine(_hide);
        _hide = StartCoroutine(HideLater());
    }

    private IEnumerator HideLater()
    {
        yield return new WaitForSecondsRealtime(_duration);
        _canvas.SetActive(false);
        _hide = null;
    }
}
