using System.IO;
using System.Text.Json;

namespace PulsePad;

public partial class MainWindow
{
    private bool editingGestures, profileError;
    internal string? TestProfile { get; init; }
    private string ProfilePath => TestProfile ?? GestureProfile.Location(Host!=null);

    private void SendProfile() => Send(new
    {
        type="profile", profile=gesture.Profile, damaged=profileError,
        gestures=GestureProfile.Gestures.Select(g=>new
        {
            id=g.Id.ToString(), count=g.Count, name=g.Name, initial=g.Default.ToString(), continuous=g.Continuous
        }),
        actions=GestureProfile.Actions.Select(a=>new
        {
            id=a.Id.ToString(), name=a.Name, group=a.Group, continuous=a.Continuous
        })
    });

    private void SetEditing(bool editing)
    {
        editingGestures=editing;
        gesture.Reset();
        waitForLift=contact;
        remainder=0;
        Send(new {type="feedback",clear=true});
    }

    private bool HandleProfile(JsonElement payload)
    {
        if(!payload.TryGetProperty("action",out var name)) return false;
        string? action=name.GetString();
        if(action=="editor")
        {
            SetEditing(payload.GetProperty("value").GetInt32()==1);
            return true;
        }
        if(action!="saveProfile") return false;
        try
        {
            if(!editingGestures || (!IsActive && TestProfile==null) || takingShot)
                throw new InvalidOperationException();
            var next=GestureProfile.Parse(payload.GetProperty("profile").GetRawText());
            // --preview is always isolated. Integration tests use their own temporary folder.
            if(!TrialOnly || TestProfile!=null) next.Save(ProfilePath);
            gesture.Profile=next;
            profileError=false;
            SendProfile();
            UpdateState();
            Send(new {type="saved",ok=true, temporary=TrialOnly && TestProfile==null});
        }
        catch(Exception ex) when(ex is InvalidOperationException or IOException or InvalidDataException
            or UnauthorizedAccessException or JsonException or KeyNotFoundException)
        {
            Send(new {type="saved",ok=false});
        }
        return true;
    }
}
