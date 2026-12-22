using System;
using System.Collections;
using System.Text;
using Newtonsoft.Json;
using UnityEngine;
using UnityEngine.Networking;

namespace AiWorld.VisualLab
{
    [RequireComponent(typeof(AudioSource))]
    public sealed class OptionalSpeech : MonoBehaviour
    {
        [Tooltip("Optional HTTP endpoint. POST JSON text, return audio/wav.")]
        public string endpoint;
        public bool readResultMessages;
        public event Action<string, string> Result;

        AudioSource source;
        AudioClip clip;
        UnityWebRequest request;
        Coroutine pending;

        void Awake() => source = GetComponent<AudioSource>();

        public void NotifyResult(string verdict, string message)
        {
            if (readResultMessages) Speak(message);
            Result?.Invoke(verdict, message);
        }

        public void Speak(string text)
        {
            if (!isActiveAndEnabled || string.IsNullOrWhiteSpace(endpoint) || string.IsNullOrWhiteSpace(text)) return;
            Cancel();
            pending = StartCoroutine(Play(text));
        }

        IEnumerator Play(string text)
        {
            using var audio = UnityWebRequestMultimedia.GetAudioClip(endpoint, AudioType.WAV);
            request = audio;
            audio.method = UnityWebRequest.kHttpVerbPOST;
            audio.uploadHandler = new UploadHandlerRaw(Encoding.UTF8.GetBytes(JsonConvert.SerializeObject(new { text })));
            audio.SetRequestHeader("Content-Type", "application/json");
            audio.timeout = 10;
            yield return audio.SendWebRequest();
            request = null;
            pending = null;
            if (audio.result != UnityWebRequest.Result.Success) yield break;
            clip = DownloadHandlerAudioClip.GetContent(audio);
            if (clip) source.PlayOneShot(clip);
        }

        public void Cancel()
        {
            request?.Abort();
            if (pending != null) StopCoroutine(pending);
            request = null;
            pending = null;
            if (source) source.Stop();
            if (clip) Destroy(clip);
            clip = null;
        }

        void OnDisable() => Cancel();
    }
}
