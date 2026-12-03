export default (contextApp) => new App(contextApp);

class App {
    constructor(context) {
        // store the context so it can be accessed later
        this.context = context;

        const input = document.getElementById('input');
        this.status = document.getElementById('translator-status');
        this.configureKeyboardOrder(input);

        input.addEventListener("focus", (event) => {
            this.context.namedCommands["DeactivateFeedback"]();
        });

        var charCount = document.getElementById('charCount');

        input.addEventListener('input', () => {
            this.status.textContent = '';
            charCount.textContent = input.value.length + '/' + input.maxLength;
            dotvvm.patchState({ TranslationErrorMessage: '', TtsAudioUrl: "", TtsErrorMessage: "", TtsNotice: "" });
        });

        charCount.textContent = input.value.length + '/' + input.maxLength;
    }

    configureKeyboardOrder(input) {
        const translate = document.querySelector('.translator-translate');
        const swap = document.querySelector('.switch-button');
        const inputSpeaker = document.querySelector('.translator-input-play');
        const outputSpeaker = document.querySelector('.translator-output-play');

        const restoreTabOrder = () => {
            translate.removeAttribute('tabindex');
            outputSpeaker.removeAttribute('tabindex');
        };
        input.addEventListener('focus', restoreTabOrder, { once: true });
        outputSpeaker.addEventListener('focus', restoreTabOrder, { once: true });

        const isTab = event => event.key === 'Tab' && !event.defaultPrevented
            && !event.altKey && !event.ctrlKey && !event.metaKey;
        let shortcutSpeaker = null;

        translate.addEventListener('keydown', event => {
            if (!isTab(event) || event.shiftKey) {
                return;
            }

            const speaker = dotvvm.state.InputTitle === 'Oostfräisk' ? inputSpeaker : outputSpeaker;
            if (!speaker.getClientRects().length || (translate.tabIndex > 0 && speaker.tabIndex > 0)) {
                return;
            }

            event.preventDefault();
            shortcutSpeaker = speaker;
            speaker.focus();
        });

        for (const speaker of [inputSpeaker, outputSpeaker]) {
            speaker.addEventListener('keydown', event => {
                if (speaker !== shortcutSpeaker || !isTab(event)) {
                    return;
                }

                // Continue through the input actions after the speaker shortcut.
                event.preventDefault();
                (event.shiftKey ? translate : swap).focus();
            });
            speaker.addEventListener('blur', () => {
                shortcutSpeaker = null;
            });
        }
    }

    async StartTranslation() {
        const { InputText, IsLoading } = dotvvm.state;
        if (IsLoading) {
            return;
        }

        dotvvm.patchState({ TranslationErrorMessage: '' });
        if (!InputText?.trim()) {
            this.status.textContent = 'Geben Sie einen Text zum Übersetzen ein.';
            document.getElementById('input').focus();
            return;
        }

        this.status.textContent = 'Übersetzung läuft.';
        try {
            await this.context.namedCommands["PrepareTranslation"]();
            await this.context.namedCommands["TranslateAsync"]();
            this.status.textContent = dotvvm.state.ShowTranslationFeedback
                ? 'Übersetzung fertig.'
                : '';
        } catch {
            dotvvm.patchState({
                IsLoading: false,
                TranslationErrorMessage: 'Die Übersetzung ist fehlgeschlagen. Bitte versuchen Sie es erneut.'
            });
            this.status.textContent = '';
        }
    }

    async StartTTS() {
        const { InputTitle, InputText, OutputText, IsLoading, IsTtsLoading } = dotvvm.state;
        const text = InputTitle === 'Oostfräisk' ? InputText : OutputText;
        if (IsLoading || IsTtsLoading || !text?.trim()) {
            return;
        }

        this.status.textContent = 'Audio wird vorbereitet.';
        try {
            await this.context.namedCommands["PrepareGenerateSpeech"]();
            await this.context.namedCommands["GenerateSpeechAsync"]();
            this.status.textContent = '';
            const audio = document.getElementById('ttsAudio');
            if (audio && audio.getAttribute('src')) {
                audio.hidden = true;
                try {
                    await audio.play();
                } catch (err) {
                    // A delayed response can outlive the browser's user gesture.
                    // Expose native controls so playback can still be started.
                    audio.hidden = false;
                    audio.focus();
                }
            }
        } catch {
            this.status.textContent = '';
            dotvvm.patchState({ TtsErrorMessage: "Die Sprachausgabe konnte nicht geladen werden. Bitte erneut versuchen.", IsTtsLoading: false });
        }
    }

    async DownloadTTS() {
        const audio = document.getElementById('ttsAudio');
        if (audio && audio.src) {
            // Create a temporary anchor element to trigger download
            const a = document.createElement('a');
            a.href = audio.src;
            a.download = 'ooversetter_audio.wav';
            document.body.appendChild(a);
            a.click();
            document.body.removeChild(a);
        }
    }

    async ToggleFeedback(show) {
        const feedbackElement = document.querySelector('.overlay-content');
        if (show) {
            feedbackElement.classList.remove('hidden');
            feedbackElement.classList.add('show');
        } else {
            feedbackElement.classList.remove('show');
            setTimeout(() => {
                feedbackElement.classList.add('hidden');
            }, 500); // Match the CSS transition duration (0.5s)
        }
    }

    async ClearInput() {
        const input = document.getElementById('input');
        await this.context.namedCommands["ClearInput"]();
        document.getElementById('charCount').textContent = '0/' + input.maxLength;
        input.focus();
        this.status.textContent = 'Eingabe gelöscht.';
    }

    async CopyOutput() {
        try {
            await navigator.clipboard.writeText(document.getElementById('translation').value);
            this.status.textContent = 'Übersetzung kopiert.';
        } catch {
            this.status.textContent = 'Kopieren fehlgeschlagen. Sie können den Text im Feld Übersetzung auswählen.';
        }
    }

}

window.onload = function () {
    const heading = document.querySelector('.ooversetter-logo');
    if (heading) {
        heading.scrollIntoView({ behavior: 'smooth', block: 'start' });
    }
};

window.addEventListener('DOMContentLoaded', function () {
    var releaseDate = new Date('2025-09-06T09:30:00Z');
    var countdownEl = document.getElementById('countdown-live');

    function updateCountdown() {
        var now = new Date();
        var diff = releaseDate - now;
        if (diff <= 0) {
            if (countdownEl) countdownEl.textContent = "Der Übersetzer ist jetzt verfügbar!";
            window.location.reload();
        } else {
            var days = Math.floor(diff / (1000 * 60 * 60 * 24));
            var hours = Math.floor((diff / (1000 * 60 * 60)) % 24);
            var minutes = Math.floor((diff / (1000 * 60)) % 60);
            var seconds = Math.floor((diff / 1000) % 60);
            if (countdownEl) {
                countdownEl.textContent =
                    days + " Tage " +
                    hours + " Std " +
                    minutes + " Min " +
                    seconds + " Sek";
            }
            setTimeout(updateCountdown, 1000);
        }
    }
    var now = new Date();
    var diff = releaseDate - now;
    if (diff > 0) {
        updateCountdown();
    }
});
