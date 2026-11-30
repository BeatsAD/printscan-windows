package main

import (
	"context"
	"errors"
	"testing"

	"dcp7180/scanbridge/internal/funnel"
)

type accountFixture struct {
	logouts int
	failure error
}

func (*accountFixture) Account(context.Context) (funnel.AccountStatus, error) {
	return funnel.AccountStatus{State: "signedIn", Name: "fixture@example.test"}, nil
}
func (*accountFixture) Login(context.Context, func(funnel.Event)) (funnel.AccountStatus, error) {
	return funnel.AccountStatus{State: "signedIn", Name: "replacement@example.test"}, nil
}
func (f *accountFixture) Logout(context.Context) error { f.logouts++; return f.failure }

func TestAccountLogoutRequiresProviderConfirmation(t *testing.T) {
	ctx := context.Background()
	f := &accountFixture{failure: errors.New("offline")}
	if got, err := accountResult(ctx, f, "status", nil); err != nil || got.Name != "fixture@example.test" || f.logouts != 0 {
		t.Fatalf("status unexpectedly changed account: %+v %v", got, err)
	}
	if got, err := accountResult(ctx, f, "logout", nil); err == nil || got.State != "" || f.logouts != 1 {
		t.Fatalf("failure was shown as successful logout: %+v %v", got, err)
	}
	f.failure = nil
	if got, err := accountResult(ctx, f, "logout", nil); err != nil || got.State != "signedOut" || f.logouts != 2 {
		t.Fatalf("successful logout not reported: %+v %v", got, err)
	}
	if got, err := accountResult(ctx, f, "login", nil); err != nil || got.Name != "replacement@example.test" || f.logouts != 2 {
		t.Fatalf("interactive reauthentication unnecessarily signed out first: %+v %v", got, err)
	}
}
