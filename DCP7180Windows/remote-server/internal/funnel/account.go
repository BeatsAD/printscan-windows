package funnel

import (
	"context"
	"errors"
	"time"

	"tailscale.com/ipn"
	"tailscale.com/ipn/ipnstate"
)

type AccountStatus struct {
	State string `json:"state"`
	Name  string `json:"name,omitempty"`
}

func (n *Node) Account(ctx context.Context) (AccountStatus, error) {
	status, err := n.client.StatusWithoutPeers(ctx)
	if err != nil {
		return AccountStatus{}, err
	}
	prefs, err := n.client.GetPrefs(ctx)
	if err != nil {
		return AccountStatus{}, err
	}
	return readAccount(status, prefs), nil
}

func readAccount(status *ipnstate.Status, prefs *ipn.Prefs) AccountStatus {
	if prefs.LoggedOut {
		return AccountStatus{State: "signedOut"}
	}
	var name string
	if prefs.Persist != nil {
		name = prefs.Persist.UserProfile.LoginName
	}
	if status.Self != nil {
		if login := status.User[status.Self.UserID].LoginName; login != "" {
			name = login
		}
		if status.Self.Expired {
			return AccountStatus{State: "needsLogin", Name: name}
		}
	}
	switch status.BackendState {
	case "NeedsLogin":
		if status.HaveNodeKey || name != "" {
			return AccountStatus{State: "needsLogin", Name: name}
		}
		return AccountStatus{State: "signedOut"}
	case "NeedsMachineAuth":
		return AccountStatus{State: "needsApproval", Name: name}
	case "Running":
		return AccountStatus{State: "signedIn", Name: name}
	}
	if status.HaveNodeKey || name != "" {
		return AccountStatus{State: "connecting", Name: name}
	}
	return AccountStatus{State: "signedOut"}
}

func (n *Node) WatchAccount(ctx context.Context, emit func(Event)) {
	ticker := time.NewTicker(3 * time.Second)
	defer ticker.Stop()
	var last AccountStatus
	for {
		account, err := n.Account(ctx)
		if err != nil {
			account = AccountStatus{State: "unknown"}
		}
		if account != last && ctx.Err() == nil {
			emit(Event{Account: &account})
			last = account
		}
		select {
		case <-ctx.Done():
			return
		case <-ticker.C:
		}
	}
}

func (n *Node) Logout(ctx context.Context) error { return n.client.Logout(ctx) }

func (n *Node) Login(ctx context.Context, emit func(Event)) (AccountStatus, error) {
	watch, err := n.client.WatchIPNBus(ctx, ipn.NotifyInitialState|ipn.NotifyNoPrivateKeys)
	if err != nil {
		return AccountStatus{}, err
	}
	defer watch.Close()
	if err = n.client.StartLoginInteractive(ctx); err != nil {
		return AccountStatus{}, err
	}
	return waitLogin(ctx, watch.Next, n.Account, emit)
}

func waitLogin(ctx context.Context, next func() (ipn.Notify, error), status func(context.Context) (AccountStatus, error), emit func(Event)) (AccountStatus, error) {
	var lastURL string
	var finished bool
	for {
		notice, err := next()
		if err != nil {
			return AccountStatus{}, err
		}
		if notice.ErrMessage != nil {
			return AccountStatus{}, errors.New("login failed")
		}
		if notice.BrowseToURL != nil && *notice.BrowseToURL != lastURL {
			if !ValidActionURL(*notice.BrowseToURL) {
				return AccountStatus{}, errors.New("invalid_action")
			}
			lastURL = *notice.BrowseToURL
			emit(Event{Stage: "login", ActionURL: lastURL})
		}
		finished = finished || lastURL != "" && notice.LoginFinished != nil
		if finished {
			account, err := status(ctx)
			if err != nil || account.State == "signedIn" || account.State == "needsApproval" {
				return account, err
			}
		}
	}
}
