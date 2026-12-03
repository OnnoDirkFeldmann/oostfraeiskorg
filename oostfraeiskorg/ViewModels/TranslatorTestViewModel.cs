using DotVVM.Framework.Binding;
using DotVVM.Framework.Controls;
using DotVVM.Framework.ViewModel;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Forms;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Mail;
using System.Threading.Tasks;
using static System.Runtime.InteropServices.JavaScript.JSType;
using oostfraeiskorg.Services;

namespace oostfraeiskorg.ViewModels;

public class TranslatorTestViewModel : MasterPageViewModel
{
    private const int MaxTextLength = 1000;
    private static readonly string ApiSaveFeedbackUrl = "https://vanmoders114-ooversetter-feedback.hf.space/gradio_api/call/save_translation";

    private readonly string BearerToken;
    private readonly string SmtpCredentialName;
    private readonly string SmtpCredentialPassword;
    private readonly TranslationCounterService _counterService;
    private readonly TtsService ttsService;

    public List<string> LanguageOptions { get; } = ["Deutsch", "English", "Oostfräisk"];

    public bool DoubleTranslationEnabled { get; } = true;

    public int MaximumTextLength {get; } = MaxTextLength;
    public string InputTitle { get; set; } = "Deutsch";
    public string TranslationTitle { get; set; } = "Oostfräisk";
    public string InputText { get; set; } = "";
    public string InputPlaceholderText { get; set; } = "Hier steht der Text.";
    public string OutputText { get; set; } = "";
    public string TranslationPlaceholderText { get; set; } = "Hier steht die Übersetzung.";
    public string TranslationText { get; set; } = "Übersetzen";
    public bool ShowTranslationFeedback { get; set; } = false;
    public bool IsLoading { get; set; } = false;
    [Bind(Direction.ServerToClient)]
    public string TtsAudioUrl { get; set; } = "";
    [Bind(Direction.ServerToClient)]
    public string TranslationErrorMessage { get; set; } = "";
    public string TtsErrorMessage { get; set; } = "";
    [Bind(Direction.ServerToClient)]
    public string TtsNotice { get; set; } = "";
    public bool IsTtsLoading { get; set; } = false;
    public bool OmniVoiceEnabled => ttsService.OmniEnabled;
    public TranslatorSpeechLabels SpeechToolbar => TranslatorSpeechLabels.For(InputTitle);
    public string TtsVoice { get; set; } = TtsService.FemaleVoice;
    public int TranslationCount { get; set; }
    public string TranslationCountStartDate { get; set; }


    public TranslatorTestViewModel(IConfiguration configuration, TranslationCounterService counterService, TtsService ttsService)
    {
        // Load settings
        BearerToken = configuration["TranslatorConfig:BearerToken"];
        if (string.IsNullOrEmpty(BearerToken))
        {
            throw new Exception("BearerToken is missing in the configuration.");
        }
        SmtpCredentialName = configuration["TranslatorConfig:SmtpCredentialName"];
        if (string.IsNullOrEmpty(SmtpCredentialName))
        {
            throw new Exception("SmtpCredentialName is missing in the configuration.");
        }
        SmtpCredentialPassword = configuration["TranslatorConfig:SmtpCredentialPassword"];
        if (string.IsNullOrEmpty(SmtpCredentialPassword))
        {
            throw new Exception("SmtpCredentialPassword is missing in the configuration.");
        }
        _counterService = counterService;
        this.ttsService = ttsService;
    }

    public override Task Init()
    {
        MasterPageTitle = "Ooversetter - Oostfräisk Woordenbauk - Ostfriesisches Wörterbuch";
        MasterPageDescription = "Ooversetter - Wörterbuch der ostfriesischen Sprache - Wörter aus dem Ostfriesischen oder ins Ostfriesische übersetzen. Die Sprache der Ostfriesen mit dem Wörterbuch für das Ostfriesische Platt als Standardostfriesisch lernen.";
        MasterPageKeywords += ", ooversetter, übersetzer, translator ostfriesische Sprache, ostfriesisch, oostfräisk";
        NormalizeLanguageSelection();

        // Load translation counter data
        TranslationCount = _counterService.GetCount();
        TranslationCountStartDate = _counterService.GetStartDate().ToString("dd.MM.yyyy");

        return base.Init();
    }

    public override Task PreRender()
    {
        NormalizeLanguageSelection();
        return base.PreRender();
    }

    public void SwitchTranslationMode()
    {
        var temp = InputTitle;
        InputTitle = TranslationTitle;
        TranslationTitle = temp;

        var tempText = InputText;
        InputText = OutputText;
        OutputText = tempText;

        NormalizeLanguageSelection();
    }

    public void ClearInput()
    {
        ClearSpeechResult();
        InputText = "";
        OutputText = "";
        TranslationErrorMessage = "";
        ShowTranslationFeedback = false;
    }

    public void DeactivateFeedback()
    {
        ShowTranslationFeedback = false;
    }

    public async Task ReportTranslationIssue()
    {
        await SentReport("Translation Issue Report", " [FEELER]");
        ShowTranslationFeedback = false;
    }

    public async Task ReportTranslationSuccess()
    {
        await SentReport("Translation Success Report", "");
        ShowTranslationFeedback = false;
    }

    private async Task SentReport(string subject, string addedMarker)
    {
        string markedOutput = OutputText + addedMarker;

        string gerText = InputTitle == "Deutsch"
            ? InputText
            : (TranslationTitle == "Deutsch" ? markedOutput : string.Empty);

        string frsText = InputTitle == "Oostfräisk"
            ? InputText
            : (TranslationTitle == "Oostfräisk" ? markedOutput : string.Empty);

        await TranslatorViewModel.SaveFeedback(gerText, frsText, ApiSaveFeedbackUrl, BearerToken);
        try
        {
            using (var client = new SmtpClient
            {
                Host = "smtp.gmail.com",
                Port = 587,
                EnableSsl = true,
                DeliveryMethod = SmtpDeliveryMethod.Network,
                UseDefaultCredentials = false,
                Credentials = new NetworkCredential(SmtpCredentialName, SmtpCredentialPassword)
            })
            {
                var mailMessage = new MailMessage
                {
                    From = new MailAddress("edufraeisk@gmail.com"),
                    Subject = subject,
                    Body = $"{InputTitle}: {InputText}\n\n{TranslationTitle}:\n\n{OutputText}{addedMarker}",
                    IsBodyHtml = false,
                };
                mailMessage.To.Add("oostfraeisk.ooversetter@gmail.com");

                client.Send(mailMessage);
            }
        }
        catch (Exception ex)
        {
            Console.WriteLine($"Error sending email: {ex.Message}");
        }
    }

    public void PrepareTranslation()
    {
        ClearSpeechResult();
        OutputText = "";
        TranslationErrorMessage = "";
        IsLoading = true;
        ShowTranslationFeedback = false;
    }

    public async Task TranslateAsync()
    {
        if (!IsAllowedPair(InputTitle, TranslationTitle))
        {
            TranslationErrorMessage = "Diese Sprachkombination wird derzeit nicht unterstützt.";
            IsLoading = false;
            ShowTranslationFeedback = false;
            return;
        }

        string translation = await TranslatorViewModel.TranslateWithFallback(InputText, InputTitle, TranslationTitle, TranslatorViewModel.SharedNllbEndpoints, BearerToken, MaxTextLength);
        IsLoading = false;
        if (translation == null)
        {
            TranslationErrorMessage = TranslatorViewModel.TranslationFailureMessage;
            return;
        }

        OutputText = translation;
        ShowTranslationFeedback = true;
    }

    public void PrepareGenerateSpeech()
    {
        ClearSpeechResult();
        IsTtsLoading = true;
    }

    public void ChangeLanguageSelection()
    {
        ClearSpeechResult();
        NormalizeLanguageSelection();
    }

    public void ClearSpeechResult()
    {
        TtsAudioUrl = "";
        TtsErrorMessage = "";
        TtsNotice = "";
    }

    public async Task GenerateSpeechAsync()
    {
        if (!IsTtsLoading)
            return;

        try
        {
            string textToSpeak = TranslationTitle == "Oostfräisk" ? OutputText : InputText;
            if (string.IsNullOrWhiteSpace(textToSpeak))
                return;

            var speech = await ttsService.SynthesizeAsync(textToSpeak, TtsVoice);
            TtsAudioUrl = speech.DataUrl;
            if (speech.UsingFallback)
                TtsNotice = "OmniVoice ist momentan nicht verfügbar. Die Piper-Ersatzstimme wird verwendet.";
        }
        catch (Exception ex)
        {
            Console.WriteLine($"TTS Error: {ex.Message}");
            TtsErrorMessage = "Die KI-Sprachausgabe konnte nicht gestartet werden. Bitte versuchen Sie es in einigen Minuten erneut.";
        }
        finally
        {
            IsTtsLoading = false;
        }
    }

    private bool IsAllowedPair(string sourceLanguage, string targetLanguage)
    {
        if (string.Equals(sourceLanguage, targetLanguage, StringComparison.Ordinal))
        {
            return false;
        }

        bool germanEnglishPair =
            (sourceLanguage == "Deutsch" && targetLanguage == "English") ||
            (sourceLanguage == "English" && targetLanguage == "Deutsch");

        return !germanEnglishPair;
    }

    public void NormalizeLanguageSelection()
    {
        if (IsAllowedPair(InputTitle, TranslationTitle))
        {
            return;
        }

        string allowedOutput = LanguageOptions.FirstOrDefault(language => IsAllowedPair(InputTitle, language));
        if (!string.IsNullOrEmpty(allowedOutput))
        {
            TranslationTitle = allowedOutput;
            return;
        }

        string allowedInput = LanguageOptions.FirstOrDefault(language => IsAllowedPair(language, TranslationTitle));
        if (!string.IsNullOrEmpty(allowedInput))
        {
            InputTitle = allowedInput;
            return;
        }

        InputTitle = "Deutsch";
        TranslationTitle = "Oostfräisk";
    }
}
