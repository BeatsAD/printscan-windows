package funnel

import (
	"context"
	"io"
	"testing"

	"tailscale.com/ipn"
	"tailscale.com/ipn/ipnstate"
	"tailscale.com/tailcfg"
	"tailscale.com/types/empty"
	"tailscale.com/types/persist"
)

func TestAccountStatusKeepsSavedIdentityDuringReconnect(t *testing.T) {
	profile := tailcfg.UserProfile{LoginName: "account@example.test"}
	prefs := &ipn.Prefs{Persist: &persist.Persist{UserProfile: profile}}
	status := &ipnstate.Status{BackendState: "Starting", HaveNodeKey: true}
	if got := readAccount(status, prefs); got.State != "connecting" || got.Name != profile.LoginName {
		t.Fatalf("offline identity = %+v", got)
	}
	status.BackendState = "Running"
	if got := readAccount(status, prefs); got.State != "signedIn" || got.Name != profile.LoginName {
		t.Fatalf("running identity = %+v", got)
	}
	status.BackendState = "NeedsLogin"
	if got := readAccount(status, prefs); got.State != "needsLogin" || got.Name != profile.LoginName {
		t.Fatalf("expired identity = %+v", got)
	}
	prefs.LoggedOut = true
	if got := readAccount(status, prefs); got.State != "signedOut" || got.Name != "" {
		t.Fatalf("logged-out identity = %+v", got)
	}
	if got := readAccount(&ipnstate.Status{BackendState: "NeedsLogin"}, &ipn.Prefs{}); got.State != "signedOut" {
		t.Fatalf("unconfigured identity = %+v", got)
	}
}

func TestAccountInteractiveLoginWaitsForProviderCompletion(t *testing.T) {
	url := "https://login.tailscale.com/a/fixture"
	state := ipn.Running
	finish := &empty.Message{}
	items := []ipn.Notify{{State: &state, LoginFinished: finish}, {BrowseToURL: &url}, {BrowseToURL: &url}, {LoginFinished: finish}}
	var events []Event
	got, err := waitLogin(context.Background(), func() (ipn.Notify, error) {
		if len(items) == 0 {
			return ipn.Notify{}, io.EOF
		}
		n := items[0]
		items = items[1:]
		return n, nil
	}, func(context.Context) (AccountStatus, error) {
		return AccountStatus{State: "signedIn", Name: "replacement@example.test"}, nil
	}, func(e Event) { events = append(events, e) })
	if err != nil || got.Name != "replacement@example.test" || len(items) != 0 || len(events) != 1 || events[0].ActionURL != url {
		t.Fatalf("login did not complete through provider: %+v %+v %v", got, events, err)
	}
	bad := "https://untrusted.example.test/"
	_, err = waitLogin(context.Background(), func() (ipn.Notify, error) { return ipn.Notify{BrowseToURL: &bad}, nil },
		func(context.Context) (AccountStatus, error) {
			t.Fatal("untrusted login completed")
			return AccountStatus{}, nil
		},
		func(Event) { t.Fatal("untrusted login URL was emitted") })
	if err == nil {
		t.Fatal("untrusted login URL was accepted")
	}
}
